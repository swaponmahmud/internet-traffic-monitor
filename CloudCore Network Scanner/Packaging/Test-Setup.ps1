[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$SetupPath,
    [Parameter(Mandatory)][ValidateSet('Missing', 'Installed')][string]$RuntimeScenario,
    [Parameter(Mandatory)][string]$ResultsDirectory,
    [switch]$DisposableGuest
)

$ErrorActionPreference = 'Stop'
if (-not $DisposableGuest) { throw 'Run this test from an interactive desktop in a disposable Windows guest.' }
if (-not [Environment]::Is64BitProcess -or $env:PROCESSOR_ARCHITECTURE -ne 'AMD64') { throw 'Use x64 PowerShell.' }

$setup = (Get-Item -LiteralPath $SetupPath).FullName
$setupInfo = (Get-Item -LiteralPath $setup).VersionInfo
if ($setupInfo.CompanyName -cne 'CloudCoreSoft' -or $setupInfo.ProductName -cne 'CloudCore IP & Port Scanner') {
    throw 'Setup publisher or product metadata is incorrect.'
}

$os = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
$product = Get-ItemProperty -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Control\ProductOptions'
$build = [int]$os.CurrentBuildNumber
if ($product.ProductType -ne 'WinNT' -or $build -lt 10240) { throw 'Use a Windows 10 or Windows 11 guest.' }
$windows = if ($build -ge 22000) { 'Windows 11' } else { 'Windows 10' }
$results = (New-Item -Path $ResultsDirectory -ItemType Directory -Force).FullName
$log = Join-Path $results 'setup.log'
$about = Join-Path $results 'about.png'
$verdict = Join-Path $results 'verdict.txt'
if ((Test-Path -LiteralPath $log) -or (Test-Path -LiteralPath $about) -or (Test-Path -LiteralPath $verdict)) {
    throw 'Use a new results directory for each run.'
}

$app = Join-Path $env:ProgramFiles 'CloudCoreSoft\CloudCore Network Scanner\CloudCoreNetworkScanner.exe'
$shortcut = Join-Path $env:ProgramData "Microsoft\Windows\Start Menu\Programs\$($setupInfo.ProductName).lnk"
$dotnet = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'
$hash = (Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash
$description = "$windows build $build | $RuntimeScenario | Setup SHA256 $hash"

function Test-DesktopRuntime {
    if (-not (Test-Path -LiteralPath $dotnet)) { return $false }
    $runtimes = & $dotnet --list-runtimes
    $versions = @{}
    foreach ($runtime in $runtimes) {
        if ($runtime -match '^Microsoft\.(WindowsDesktop|NETCore)\.App (10\.0\.\d+) \[') {
            $framework = $Matches[1]
            $version = [version]$Matches[2]
            if (-not $versions.ContainsKey($framework) -or $version -gt $versions[$framework]) {
                $versions[$framework] = $version
            }
        }
    }
    return $versions.ContainsKey('WindowsDesktop') -and $versions.ContainsKey('NETCore') -and
        $versions.NETCore -ge $versions.WindowsDesktop
}

try {
    Set-Content -LiteralPath $verdict -Value "RUNNING $description"
    if (Test-Path -LiteralPath $app) { throw 'Restore a guest without the application installed.' }
    if ((Test-DesktopRuntime) -ne ($RuntimeScenario -eq 'Installed')) {
        throw "Guest runtime state is incompatible with the $RuntimeScenario scenario."
    }

    $install = Start-Process -FilePath $setup -ArgumentList "/quiet /norestart /log `"$log`"" -Wait -PassThru -WindowStyle Hidden
    if ($install.ExitCode -ne 0) { throw "Setup ended with exit code $($install.ExitCode). See $log." }
    if (-not (Test-DesktopRuntime)) { throw 'A compatible x64 .NET Desktop Runtime is missing after setup.' }

    $trace = Get-Content -LiteralPath $log -Raw
    if ($RuntimeScenario -eq 'Installed') {
        if ($trace -notmatch 'Detected package: MicrosoftDesktopRuntime, state: Present' -or
            $trace -match '(?:Acquiring package|Applying execute package): MicrosoftDesktopRuntime') {
            throw 'Setup did not skip runtime download and installation.'
        }
    } else {
        $expected = @(
            'Acquiring package: MicrosoftDesktopRuntime,.*download from: https://builds\.dotnet\.microsoft\.com/'
            'Verified acquired payload: MicrosoftDesktopRuntime at path:'
            'Applying execute package: MicrosoftDesktopRuntime'
            'Applied execute package: MicrosoftDesktopRuntime, result: 0x0'
            'Applying execute package: CloudCoreNetworkScanner'
        )
        $position = 0
        foreach ($pattern in $expected) {
            $match = [regex]::new($pattern).Match($trace, $position)
            if (-not $match.Success) { throw "Setup did not log the expected prerequisite step ($pattern)." }
            $position = $match.Index + $match.Length
        }
    }

    if (-not (Test-Path -LiteralPath $shortcut)) { throw 'Setup did not create the Start menu shortcut.' }
    $appInfo = (Get-Item -LiteralPath $app).VersionInfo
    if ($appInfo.CompanyName -cne 'CloudCoreSoft' -or $appInfo.ProductName -cne $setupInfo.ProductName -or
        ([version]$appInfo.FileVersion).ToString(3) -cne ([version]$setupInfo.FileVersion).ToString(3)) {
        throw 'Installed app publisher or version does not match setup.'
    }

    $process = Start-Process -FilePath $app -ArgumentList "--verify-about `"$about`"" -PassThru
    if (-not $process.WaitForExit(30000)) {
        $process.Kill()
        throw 'The installed app did not complete the About check.'
    }
    if ($process.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $about)) {
        throw 'The installed About check failed.'
    }

    Set-Content -LiteralPath $verdict -Value "PASS $description | runtime path, installation, launcher and About verified."
    Get-Content -LiteralPath $verdict
} catch {
    Set-Content -LiteralPath $verdict -Value "FAIL $description | $($_.Exception.Message)"
    throw
}
