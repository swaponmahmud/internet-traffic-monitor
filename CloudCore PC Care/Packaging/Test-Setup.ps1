[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateSet('Missing', 'Installed')]
    [string]$RuntimeScenario,
    [Parameter(Mandatory)]
    [string]$SetupPath,
    [Parameter(Mandatory)]
    [string]$ResultsDirectory,
    [string]$PreinstallRuntimePath,
    [switch]$DisposableGuest
)

$ErrorActionPreference = 'Stop'
if (-not $DisposableGuest) { throw 'Run this test only in a disposable Windows guest.' }
if ($PreinstallRuntimePath -and $RuntimeScenario -ne 'Installed') {
    throw 'The runtime fixture is only used for the Installed scenario.'
}

$setup = (Resolve-Path -LiteralPath $SetupPath).Path
$setupMetadata = (Get-Item -LiteralPath $setup).VersionInfo
if ($setupMetadata.CompanyName -cne 'CloudCoreSoft' -or $setupMetadata.ProductName -cne 'CloudCore PC Care') {
    throw 'The selected setup does not identify CloudCoreSoft and CloudCore PC Care.'
}
$setupVersion = ([version]$setupMetadata.FileVersion).ToString(3)
$setupHash = (Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash
if (-not [Environment]::Is64BitProcess -or $env:PROCESSOR_ARCHITECTURE -ne 'AMD64') {
    throw 'Run the test in x64 PowerShell on an x64 Windows guest.'
}
$os = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
$osType = Get-ItemProperty -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Control\ProductOptions'
if ($osType.ProductType -ne 'WinNT' -or [int]$os.CurrentBuildNumber -lt 10240) {
    throw 'The release verification guest must run Windows 10 or Windows 11, not Windows Server.'
}
$windows = if ([int]$os.CurrentBuildNumber -ge 22000) { 'Windows 11' } else { 'Windows 10' }
$results = (New-Item -ItemType Directory -Force -Path $ResultsDirectory).FullName
$log = Join-Path $results 'setup.log'
$verdict = Join-Path $results 'verdict.txt'
$about = Join-Path $results 'about.txt'
if ((Test-Path -LiteralPath $log) -or (Test-Path -LiteralPath $verdict) -or (Test-Path -LiteralPath $about)) {
    throw 'Use a new results directory so the logs and verdict identify only this test run.'
}
$app = Join-Path $env:ProgramFiles 'CloudCoreSoft\CloudCore PC Care\CloudCorePcCare.exe'
$shortcut = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\CloudCore PC Care.lnk'
$dotnet = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'
$description = "$windows build $($os.CurrentBuildNumber) | runtime $RuntimeScenario | Setup $setupVersion | SHA256 $setupHash"

function Test-DesktopRuntime {
    if (-not (Test-Path -LiteralPath $dotnet)) { return $false }
    $runtimes = & $dotnet --list-runtimes
    return [bool]($runtimes -match '^Microsoft\.WindowsDesktop\.App 10\.0\.\d+ \[')
}

try {
    Set-Content -LiteralPath $verdict -Value "RUNNING $description"
    if (Test-Path -LiteralPath $app) { throw 'The app is already installed. Restore a clean guest.' }

    if (-not (Test-DesktopRuntime) -and $PreinstallRuntimePath) {
        $runtimeExe = (Resolve-Path -LiteralPath $PreinstallRuntimePath).Path
        $signature = Get-AuthenticodeSignature -FilePath $runtimeExe
        if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch '(?:^|, )O=Microsoft Corporation(?:,|$)') {
            throw 'The fixture installer requires a valid Microsoft Authenticode signature.'
        }
        $runtime = Start-Process -FilePath $runtimeExe -ArgumentList '/install /quiet /norestart' -Wait -PassThru -WindowStyle Hidden
        if ($runtime.ExitCode -ne 0) { throw "The fixture runtime installer exited with $($runtime.ExitCode)." }
    }

    if ((Test-DesktopRuntime) -ne ($RuntimeScenario -eq 'Installed')) {
        throw "The test guest does not match the requested $RuntimeScenario runtime scenario."
    }

    $install = Start-Process -FilePath $setup -ArgumentList "/quiet /norestart /log `"$log`"" -Wait -PassThru -WindowStyle Hidden
    if ($install.ExitCode -ne 0) { throw "Setup.exe exited with $($install.ExitCode). See $log." }
    if (-not (Test-DesktopRuntime)) { throw 'A compatible .NET Desktop Runtime was not installed.' }

    $trace = Get-Content -LiteralPath $log -Raw
    $acquire = 'Acquiring package: MicrosoftDesktopRuntime,.*download from: https://builds\.dotnet\.microsoft\.com/'
    $execute = 'Applying execute package: MicrosoftDesktopRuntime'
    if ($RuntimeScenario -eq 'Installed') {
        if ($trace -notmatch 'Detected package: MicrosoftDesktopRuntime, state: Present' -or
            $trace -match "Acquiring package: MicrosoftDesktopRuntime|$execute") {
            throw 'Setup did not skip acquisition and execution of the existing runtime.'
        }
    } else {
        $verified = 'Verified acquired payload: MicrosoftDesktopRuntime at path:'
        $runtimeApplied = 'Applied execute package: MicrosoftDesktopRuntime, result: 0x0'
        $appExecute = 'Applying execute package: CloudCorePcCare'
        $positions = @($acquire, $verified, $execute, $runtimeApplied, $appExecute) | ForEach-Object {
            $entry = [regex]::Match($trace, $_)
            if ($entry.Success) { $entry.Index } else { -1 }
        }
        for ($step = 0; $step -lt $positions.Length; $step++) {
            if ($positions[$step] -lt 0 -or ($step -gt 0 -and $positions[$step] -le $positions[$step - 1])) {
                throw 'The setup log does not show the runtime being downloaded from Microsoft, verified, and installed before the app.'
            }
        }
    }

    if (-not (Test-Path -LiteralPath $shortcut)) { throw 'The Start menu shortcut is missing.' }
    $appMetadata = (Get-Item -LiteralPath $app).VersionInfo
    if ($appMetadata.CompanyName -cne 'CloudCoreSoft' -or ([version]$appMetadata.FileVersion).ToString(3) -cne $setupVersion) {
        throw 'The installed application publisher or version does not match this Setup.'
    }

    $process = Start-Process -FilePath $app -ArgumentList "--verify-about `"$about`"" -PassThru
    if (-not $process.WaitForExit(30000)) {
        $process.Kill()
        throw 'The installed app did not complete its About check within 30 seconds.'
    }
    if ($process.ExitCode -ne 0 -or -not ((Get-Content -LiteralPath $about -Raw) -cmatch 'Publisher: CloudCoreSoft')) {
        throw 'The installed About publisher check failed.'
    }
    Set-Content -LiteralPath $verdict -Value "PASS $description | runtime branch, installation and About verified."
    Get-Content -LiteralPath $verdict
} catch {
    Set-Content -LiteralPath $verdict -Value "FAIL $description | $($_.Exception.Message)"
    throw
}
