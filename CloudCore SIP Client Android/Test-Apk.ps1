#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $ApkPath,
    [ValidatePattern('^emulator-\d+$')] [string] $Serial = 'emulator-5554',
    [switch] $PackageOnly
)

$ErrorActionPreference = 'Stop'
$package = 'com.cloudcoresoft.sipclient'
$publisher = 'CloudCoreSoft'
$apk = (Resolve-Path -LiteralPath $ApkPath).Path
$sdk = @($env:ANDROID_HOME, $env:ANDROID_SDK_ROOT, (Join-Path $env:LOCALAPPDATA 'Android\Sdk')) |
    Where-Object { $_ -and (Test-Path -LiteralPath (Join-Path $_ 'build-tools\36.0.0\aapt2.exe')) } |
    Select-Object -First 1
if (!$sdk) { throw 'Set ANDROID_HOME to an SDK with Android Build-Tools 36.0.0 installed.' }

function Invoke-Checked([string] $Program, [string[]] $Arguments) {
    & $Program @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$(Split-Path -Leaf $Program) $($Arguments[0]) exited with code $LASTEXITCODE." }
}

$buildTools = Join-Path $sdk 'build-tools\36.0.0'
$aapt2 = Join-Path $buildTools 'aapt2.exe'
Invoke-Checked (Join-Path $buildTools 'zipalign.exe') @('-c', '-P', '16', '4', $apk)
$signature = Invoke-Checked (Join-Path $buildTools 'apksigner.bat') @('verify', '--verbose', '--print-certs', $apk)
if ($signature -cnotcontains "Signer #1 certificate DN: CN=$publisher, O=$publisher") {
    throw "The APK certificate does not identify $publisher."
}

$badging = Invoke-Checked $aapt2 @('dump', 'badging', $apk)
if (($badging -join "`n") -notmatch [regex]::Escape("package: name='$package'")) {
    throw 'APK package identity does not match CloudCore SIP Client.'
}

$manifest = (Invoke-Checked $aapt2 @('dump', 'xmltree', $apk, '--file', 'AndroidManifest.xml')) -join "`n"
$publisherResource = [regex]::Match($manifest, 'android:name\(0x[0-9a-f]+\)="com\.cloudcoresoft\.publisher"[^\r\n]*\n\s+A: [^\r\n]*android:value\(0x[0-9a-f]+\)=@(0x[0-9a-f]+)')
if (!$publisherResource.Success) { throw 'The APK manifest is missing the publisher metadata.' }
$resources = (Invoke-Checked $aapt2 @('dump', 'resources', $apk)) -join "`n"
$publisherResourceId = $publisherResource.Groups[1].Value
$expectedResource = '(?m)^\s*resource ' + [regex]::Escape($publisherResourceId) +
    ' string/publisher[^\r\n]*\n\s+\(\) "' + [regex]::Escape($publisher) + '"\s*$'
if ($resources -cnotmatch $expectedResource) { throw "The packaged publisher value must be $publisher." }

$archive = [IO.Compression.ZipFile]::OpenRead($apk)
try {
    foreach ($abi in 'arm64-v8a', 'x86_64') {
        if (!$archive.GetEntry("lib/$abi/libcloudcore_sip_engine.so")) { throw "Missing SIP engine for $abi." }
    }
    $ringtone = $archive.GetEntry('assets/engine/sounds/ring.wav')
    if (!$ringtone -or $ringtone.Length -le 44 -or $ringtone.CompressedLength -ne $ringtone.Length) {
        throw 'The APK must contain an uncompressed ringtone WAV for Android playback.'
    }
}
finally {
    $archive.Dispose()
}

Write-Output "Verified the CloudCore SIP Client APK, $publisher publisher metadata and signature, and both native ABIs."
if ($PackageOnly) { return }

$adb = Join-Path $sdk 'platform-tools\adb.exe'
function Invoke-Adb([string[]] $Arguments) {
    Invoke-Checked $adb (@('-s', $Serial) + $Arguments)
}

function Get-UiNode([string] $Text, [switch] $Contains) {
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    $temporary = "/data/local/tmp/cloudcore-ui-smoke-$PID.xml"
    do {
        try {
            Invoke-Adb @('shell', 'uiautomator', 'dump', $temporary) | Out-Null
            [xml] $tree = (Invoke-Adb @('shell', 'cat', $temporary)) -join "`n"
        }
        catch {
            if ([DateTime]::UtcNow -ge $deadline) { throw }
            Start-Sleep -Milliseconds 400
            continue
        }
        foreach ($node in $tree.SelectNodes('//node')) {
            $label = $node.GetAttribute('text')
            $description = $node.GetAttribute('content-desc')
            if (($Contains -and ($label.Contains($Text) -or $description.Contains($Text))) -or
                (!$Contains -and ($label -ceq $Text -or $description -ceq $Text))) {
                return $node
            }
        }
        Start-Sleep -Milliseconds 400
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "The emulator did not show '$Text'."
}

function Press-UiNode($Node) {
    $bounds = [regex]::Match($Node.GetAttribute('bounds'), '\[(\d+),(\d+)\]\[(\d+),(\d+)\]')
    if (!$bounds.Success) { throw 'Could not find the Android control bounds.' }
    $x = [int] (([int] $bounds.Groups[1].Value + [int] $bounds.Groups[3].Value) / 2)
    $y = [int] (([int] $bounds.Groups[2].Value + [int] $bounds.Groups[4].Value) / 2)
    Invoke-Adb @('shell', 'input', 'tap', "$x", "$y")
}

if ((Invoke-Adb @('shell', 'getprop', 'ro.kernel.qemu')).Trim() -ne '1') {
    throw 'Start an Android emulator and pass its serial with -Serial.'
}
if ((Invoke-Adb @('shell', 'getprop', 'sys.boot_completed')).Trim() -ne '1') {
    throw 'Wait for the Android emulator to finish starting.'
}

Invoke-Adb @('install', '-r', $apk)
Invoke-Adb @('shell', 'am', 'force-stop', $package)
Invoke-Adb @('shell', 'am', 'start', '-W', '-n', "$package/.MainActivity")
try {
    $menu = Get-UiNode 'App menu'
    if ($menu.GetAttribute('text')) { throw 'The Android gear menu should show only an icon.' }
    Press-UiNode $menu
    Press-UiNode (Get-UiNode 'About')
    $null = Get-UiNode "Publisher: $publisher" -Contains
    $null = Get-UiNode 'https://cloudcoresoft.com/' -Contains
}
finally {
    Invoke-Adb @('shell', 'rm', '-f', "/data/local/tmp/cloudcore-ui-smoke-$PID.xml")
}
Write-Output "Verified emulator installation and the visible About publisher and website."
