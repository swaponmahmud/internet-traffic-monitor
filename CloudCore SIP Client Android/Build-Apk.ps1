#requires -Version 7.0
[CmdletBinding()]
param(
    [switch] $Offline,
    [string] $GradleExecutable = "$PSScriptRoot\gradlew.bat",
    [string] $RingtoneWav
)

$ErrorActionPreference = 'Stop'
$ringtone = if ($RingtoneWav) {
    Get-Item -LiteralPath $RingtoneWav
}
if ($ringtone -and ($ringtone.PSIsContainer -or $ringtone.Extension -ine '.wav' -or !$ringtone.Length)) {
    throw 'RingtoneWav must be a nonempty 16-bit PCM WAV file.'
}

function Invoke-Checked {
    param([string] $Program, [string[]] $Arguments)

    & $Program @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "$(Split-Path -Leaf $Program) exited with code $LASTEXITCODE."
    }
}

$sdk = @($env:ANDROID_HOME, $env:ANDROID_SDK_ROOT, (Join-Path $env:LOCALAPPDATA 'Android\Sdk')) |
    Where-Object { $_ -and (Test-Path -LiteralPath (Join-Path $_ 'platforms\android-36\android.jar')) } |
    Select-Object -First 1
if (!$sdk) { throw 'Android SDK Platform 36 is required. Set ANDROID_HOME to your Android SDK directory.' }

$javaHome = @($env:JAVA_HOME, 'C:\Program Files\Java\jdk-17', 'C:\Program Files\Android\Android Studio\jbr') |
    Where-Object { $_ -and (Test-Path -LiteralPath (Join-Path $_ 'bin\keytool.exe')) } |
    Select-Object -First 1
if (!$javaHome) { throw 'Set JAVA_HOME to a JDK 17 or newer installation.' }

$buildTools = Join-Path $sdk 'build-tools\36.0.0'
$zipalign = Join-Path $buildTools 'zipalign.exe'
$apksigner = Join-Path $buildTools 'apksigner.bat'
$aapt2 = Join-Path $buildTools 'aapt2.exe'
foreach ($tool in $zipalign, $apksigner, $aapt2) {
    if (!(Test-Path -LiteralPath $tool -PathType Leaf)) { throw "Android SDK Build-Tools 36.0.0 is missing $tool." }
}

$engine = Join-Path $PSScriptRoot 'Native\payload\jniLibs\arm64-v8a\libcloudcore_sip_engine.so'
if (!(Test-Path -LiteralPath $engine -PathType Leaf)) {
    throw 'The ARM64 SIP engine is missing. Build the Android native payload first. See Native/README.md.'
}

$previousJavaHome = $env:JAVA_HOME
$previousSdkHome = $env:ANDROID_HOME
$previousSdkRoot = $env:ANDROID_SDK_ROOT
$previousSigningPassword = $env:CLOUDCORE_SIP_ANDROID_STORE_PASS
$work = (New-Item -ItemType Directory -Path (Join-Path $PSScriptRoot '.cache') -Force).FullName
$buildLock = [System.IO.File]::Open((Join-Path $work 'build-apk.lock'), 'OpenOrCreate', 'ReadWrite', 'None')
try {
    $env:JAVA_HOME = $javaHome
    $env:ANDROID_HOME = $sdk
    $env:ANDROID_SDK_ROOT = $sdk
    $gradleArguments = @('--no-daemon', '-p', $PSScriptRoot, ':app:assembleRelease')
    if ($Offline) { $gradleArguments += '--offline' }
    if ($ringtone) {
        $ringtoneAssets = Join-Path $work 'ringtone-assets'
        $ringtoneDirectory = New-Item -ItemType Directory -Path (Join-Path $ringtoneAssets 'engine\sounds') -Force
        Copy-Item -LiteralPath $ringtone.FullName -Destination (Join-Path $ringtoneDirectory.FullName 'ring.wav') -Force
        $gradleArguments += "-PcloudcoreRingtoneAssets=$ringtoneAssets"
    }
    Invoke-Checked $GradleExecutable $gradleArguments

    $unsigned = Join-Path $PSScriptRoot 'app\build\outputs\apk\release\app-release-unsigned.apk'
    $badging = Invoke-Checked $aapt2 @('dump', 'badging', $unsigned)
    $version = [regex]::Match(($badging -join "`n"), "(?m)^package: name='com\.cloudcoresoft\.sipclient'.*? versionName='(\d+\.\d+\.\d+)'\s")
    if (!$version.Success) { throw 'The APK has unexpected package or version metadata.' }

    $signing = (New-Item -ItemType Directory -Path (Join-Path $PSScriptRoot 'signing') -Force).FullName
    $key = Join-Path $signing 'cloudcore-sip-client.p12'
    $secret = Join-Path $signing 'store-password.xml'
    if (!(Test-Path -LiteralPath $secret -PathType Leaf)) {
        if (Test-Path -LiteralPath $key -PathType Leaf) {
            throw 'The APK key exists, but its DPAPI-protected password file is missing. Restore the original password file to keep update compatibility.'
        }
        $passwordBytes = [System.Security.Cryptography.RandomNumberGenerator]::GetBytes(32)
        try {
            ConvertTo-SecureString -AsPlainText -Force -String ([Convert]::ToHexString($passwordBytes)) |
                Export-Clixml -LiteralPath $secret
        }
        finally {
            [System.Security.Cryptography.CryptographicOperations]::ZeroMemory($passwordBytes)
        }
    }
    $securePassword = Import-Clixml -LiteralPath $secret
    $env:CLOUDCORE_SIP_ANDROID_STORE_PASS = [System.Net.NetworkCredential]::new('', $securePassword).Password
    if (!(Test-Path -LiteralPath $key -PathType Leaf)) {
        $keytool = Join-Path $javaHome 'bin\keytool.exe'
        Invoke-Checked $keytool @('-genkeypair', '-storetype', 'PKCS12', '-keystore', $key, '-alias', 'cloudcoresoft',
            '-storepass:env', 'CLOUDCORE_SIP_ANDROID_STORE_PASS', '-keypass:env', 'CLOUDCORE_SIP_ANDROID_STORE_PASS',
            '-keyalg', 'RSA', '-keysize', '3072', '-validity', '10000', '-dname', 'CN=CloudCoreSoft,O=CloudCoreSoft')
    }

    $output = (New-Item -ItemType Directory -Path (Join-Path $PSScriptRoot 'artifacts\apk') -Force).FullName
    $aligned = Join-Path $work 'app-release-aligned.apk'
    $signed = Join-Path $work 'app-release-signed.apk'
    $suffix = if ($ringtone) { '-Ringtone' } else { '' }
    $apk = Join-Path $output "CloudCoreSipClient-Android-$($version.Groups[1].Value)$suffix.apk"

    Invoke-Checked $zipalign @('-f', '-P', '16', '4', $unsigned, $aligned)
    Invoke-Checked $apksigner @('sign', '--ks', $key, '--ks-key-alias', 'cloudcoresoft',
        '--ks-pass', 'env:CLOUDCORE_SIP_ANDROID_STORE_PASS', '--v4-signing-enabled', 'false', '--out', $signed, $aligned)
    Invoke-Checked $zipalign @('-c', '-P', '16', '4', $signed)
    Invoke-Checked $apksigner @('verify', '--verbose', '--print-certs', $signed)
    Copy-Item -LiteralPath $signed -Destination $apk -Force
    Get-FileHash -LiteralPath $apk -Algorithm SHA256
}
finally {
    $buildLock.Dispose()
    $env:JAVA_HOME = $previousJavaHome
    $env:ANDROID_HOME = $previousSdkHome
    $env:ANDROID_SDK_ROOT = $previousSdkRoot
    $env:CLOUDCORE_SIP_ANDROID_STORE_PASS = $previousSigningPassword
}
