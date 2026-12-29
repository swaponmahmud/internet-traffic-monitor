[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$InputDirectory,
    [Parameter(Mandatory)][string]$EvidenceDirectory,
    [Parameter(Mandatory)][string]$PythonExe,
    [Parameter(Mandatory)][ValidateSet('Windows10','Windows11')][string]$OperatingSystem,
    [ValidateSet('Both','InstalledRuntime')][string]$Mode = 'Both'
)

$ErrorActionPreference = 'Stop'
$expectedHash = (Get-Content -LiteralPath (Join-Path $InputDirectory 'Setup.sha256') -Raw).Trim()
$exe = Join-Path $InputDirectory 'Setup.exe'
$program = Join-Path $env:ProgramFiles 'CloudCoreSoft/CloudCore SFTP/CloudCoreSftp.exe'
$evidence = New-Item -ItemType Directory -Force -Path $EvidenceDirectory
Start-Transcript -LiteralPath (Join-Path $evidence.FullName 'verification.log') -Force | Out-Null

Add-Type -TypeDefinition @'
using System.Runtime.InteropServices;
using System.Text;
public static class CloudCoreQaInstaller {
    [DllImport("msi.dll", CharSet=CharSet.Unicode)]
    public static extern uint MsiGetShortcutTarget(string shortcut, StringBuilder product, StringBuilder feature, StringBuilder component);
    [DllImport("msi.dll", CharSet=CharSet.Unicode)]
    public static extern int MsiGetComponentPath(string product, string component, StringBuilder path, ref uint capacity);
}
'@

function Get-InstalledShortcutTarget([string]$Shortcut) {
    $shell = New-Object -ComObject WScript.Shell
    $path = $shell.CreateShortcut($Shortcut).TargetPath
    if ($path) { return $path }

    $product = [System.Text.StringBuilder]::new(39)
    $feature = [System.Text.StringBuilder]::new(256)
    $component = [System.Text.StringBuilder]::new(39)
    if ([CloudCoreQaInstaller]::MsiGetShortcutTarget($Shortcut, $product, $feature, $component) -ne 0) {
        throw 'Failed to resolve the advertised Start menu shortcut.'
    }
    $pathBuffer = [System.Text.StringBuilder]::new(2048)
    [uint32]$capacity = $pathBuffer.Capacity
    if ([CloudCoreQaInstaller]::MsiGetComponentPath($product.ToString(), $component.ToString(), $pathBuffer, [ref]$capacity) -ne 3) {
        throw 'The Start menu shortcut does not point to an installed component.'
    }
    return $pathBuffer.ToString()
}

function Has-CompatibleRuntime {
    $dotnet = Join-Path $env:ProgramFiles 'dotnet/dotnet.exe'
    if (-not (Test-Path -LiteralPath $dotnet)) { return $false }
    $runtimes = & $dotnet --list-runtimes
    return [bool](($runtimes -match '^Microsoft.WindowsDesktop.App 10\.0\.\d+ ') -and
                  ($runtimes -match '^Microsoft.NETCore.App 10\.0\.\d+ '))
}

function Invoke-Setup([string]$Action, [string]$LogName) {
    $log = Join-Path $evidence.FullName $LogName
    $arguments = '{0} -quiet -norestart -log "{1}"' -f $Action, $log
    $setup = Start-Process -FilePath $exe -ArgumentList $arguments -PassThru -WindowStyle Hidden
    try {
        if (-not $setup.WaitForExit(240000)) { throw "Setup timed out. See $LogName." }
        if ($setup.ExitCode -ne 0) { throw "Setup exited with $($setup.ExitCode). See $LogName." }
    } finally { $setup.Dispose() }
    if (-not (Test-Path -LiteralPath $log)) { throw "Setup log $LogName is missing." }
    return $log
}

function Assert-InstalledTabs([string]$Pass) {
    $info = (Get-Item -LiteralPath $program).VersionInfo
    if ($info.CompanyName -cne 'CloudCoreSoft' -or $info.ProductVersion -notmatch '^1\.5\.0(?:[.+-].*)?$') {
        throw "Unexpected installed executable version or publisher for $Pass."
    }
    $shortcut = Join-Path ([Environment]::GetFolderPath('CommonPrograms')) 'CloudCore SFTP.lnk'
    if (-not (Test-Path -LiteralPath $shortcut)) { throw "Start menu shortcut is missing for $Pass." }
    if ((Get-InstalledShortcutTarget $shortcut) -ine $program) { throw "Start menu shortcut target is wrong for $Pass." }
    & powershell.exe -NoProfile -STA -ExecutionPolicy Bypass -File (Join-Path $InputDirectory 'Verify-About.ps1') -AppExe $program
    if ($LASTEXITCODE -ne 0) { throw "The installed About window failed validation for $Pass." }

    $work = Join-Path $env:TEMP ('CloudCoreSftp-QA-' + [Guid]::NewGuid().ToString('N'))
    $fixture = New-Item -ItemType Directory -Force -Path (Join-Path $work 'artifacts')
    $smoke = New-Item -ItemType Directory -Force -Path (Join-Path $work 'Smoke')
    Copy-Item -LiteralPath (Join-Path $InputDirectory 'tab_ui_fixture.py'),(Join-Path $InputDirectory 'verify-tabs.ps1') -Destination $fixture.FullName
    Copy-Item -LiteralPath (Join-Path $InputDirectory 'sftp_fixture.py') -Destination $smoke.FullName
    $env:PYTHONPATH = Join-Path $InputDirectory 'python-packages'
    & $PythonExe (Join-Path $fixture.FullName 'tab_ui_fixture.py') $program
    if ($LASTEXITCODE -ne 0) { throw "Two-host tab test failed for $Pass." }
    Copy-Item -LiteralPath (Join-Path $fixture.FullName 'connection-tabs-1.5.0.png') -Destination (Join-Path $evidence.FullName "$Pass-tabs.png")
    Write-Output "PASS: installed 1.5.0 publisher, About, and two-host isolation ($Pass)."
}

try {
    $windows = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
    $build = [int]$windows.CurrentBuildNumber
    $architecture = $env:PROCESSOR_ARCHITECTURE
    Write-Output "$OperatingSystem build $build, edition $($windows.EditionID), architecture $architecture"
    if ($architecture -ne 'AMD64' -or ($OperatingSystem -eq 'Windows10' -and $build -notin 19044,19045) -or
        ($OperatingSystem -eq 'Windows11' -and $build -lt 22000) -or $windows.InstallationType -ne 'Client') {
        throw 'The test requires the matching Windows desktop x64 OS.'
    }
    $hash = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash
    if ($hash -ine $expectedHash) { throw "Setup SHA-256 mismatch ($hash)." }
    Write-Output "Setup SHA-256 $hash"
    if ($Mode -eq 'Both') {
        if (Has-CompatibleRuntime) { throw 'The clean-test guest already has the compatible Desktop Runtime.' }
        $missing = Invoke-Setup '' 'missing-runtime.log'
        if (-not (Select-String -LiteralPath $missing -Quiet -Pattern 'Detected package: DesktopRuntime, state: Absent') -or
            -not (Select-String -LiteralPath $missing -Quiet -Pattern 'Acquiring package: DesktopRuntime.*https://builds\.dotnet\.microsoft\.com') -or
            -not (Select-String -LiteralPath $missing -Quiet -Pattern 'Applied execute package: DesktopRuntime, result: 0x0') -or
            -not (Has-CompatibleRuntime)) {
            throw 'Setup did not prove download and installation of the missing runtime.'
        }
        Assert-InstalledTabs 'missing-runtime'
        $null = Invoke-Setup '-uninstall' 'uninstall-test-app.log'
        if (Test-Path -LiteralPath $program) { throw 'The disposable installation did not uninstall.' }
    }

    if (-not (Has-CompatibleRuntime)) { throw 'Expected a compatible x64 Desktop Runtime before installation.' }
    $present = Invoke-Setup '' 'present-runtime.log'
    if (-not (Select-String -LiteralPath $present -Quiet -Pattern 'Detected package: DesktopRuntime, state: Present') -or
        (Select-String -LiteralPath $present -Quiet -Pattern 'Acquiring package: DesktopRuntime|Applying execute package: DesktopRuntime')) {
        throw 'Setup did not prove it skipped the installed runtime.'
    }
    Assert-InstalledTabs 'present-runtime'
    Set-Content -LiteralPath (Join-Path $evidence.FullName 'result.txt') -Value "PASS $OperatingSystem $build $Mode"
}
catch {
    Set-Content -LiteralPath (Join-Path $evidence.FullName 'result.txt') -Value "FAIL $OperatingSystem $Mode - $_"
    throw
}
finally { Stop-Transcript | Out-Null }
