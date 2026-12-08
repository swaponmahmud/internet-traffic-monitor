[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Setup,
    [Parameter(Mandatory)][string]$OfflineMsi,
    [Parameter(Mandatory)][string]$LogDirectory,
    [string]$PreviousOfflineMsi,
    [switch]$RequireRuntimeAbsent
)

$ErrorActionPreference = 'Stop'
$Setup = (Resolve-Path -LiteralPath $Setup).Path
$OfflineMsi = (Resolve-Path -LiteralPath $OfflineMsi).Path
New-Item -ItemType Directory -Path $LogDirectory -Force | Out-Null
$LogDirectory = (Resolve-Path -LiteralPath $LogDirectory).Path
$name = 'CloudCore Internet Meter'
$publisher = 'CloudCoreSoft'
$serviceName = 'InternetTrafficMonitorCapture'
$appFolder = Join-Path $env:ProgramFiles "$publisher\$name"
$oldFolder = Join-Path $env:ProgramFiles "$publisher\Internet Traffic Monitor"
$oldDataFolder = Join-Path $env:LOCALAPPDATA "$publisher\Internet Traffic Monitor"
$runKey = 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Run'
$version = (Get-Item -LiteralPath $Setup).VersionInfo.ProductVersion

function Assert-Branding([string]$Path) {
    $metadata = (Get-Item -LiteralPath $Path).VersionInfo
    if ($metadata.ProductName -ne $name -or $metadata.CompanyName -ne $publisher) {
        throw "Unexpected product or company metadata in $Path."
    }
}

function Invoke-Package([string]$Command, [string[]]$Arguments, [string]$Step) {
    $log = Join-Path $LogDirectory "$Step.log"
    $process = Start-Process -FilePath $Command -ArgumentList ($Arguments + @('/log', ('"{0}"' -f $log))) -PassThru -WindowStyle Hidden
    if (-not $process.WaitForExit(180000)) { throw "$Step timed out. See $log." }
    if ($process.ExitCode -ne 0) { throw "$Step returned $($process.ExitCode). See $log." }
}

function Get-InstalledProduct {
    $products = @(Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*' |
        Where-Object { $_.DisplayName -eq $name -and $_.WindowsInstaller -eq 1 })
    if ($products.Count -ne 1 -or $products[0].Publisher -ne $publisher -or $products[0].DisplayVersion -ne $version) {
        throw 'Unexpected Windows Installer product registration.'
    }
    return $products[0]
}

function Assert-Installed([string]$Step) {
    $product = Get-InstalledProduct
    $service = Get-Service $serviceName
    if ($service.Status -ne 'Running' -or $service.StartType -ne 'Automatic' -or
        $service.DisplayName -ne "$name Capture") { throw 'The renamed capture service is not running automatically.' }

    $exe = Join-Path $appFolder 'InternetTrafficMonitor.exe'
    Assert-Branding $exe
    Assert-Branding (Join-Path $appFolder 'Capture\InternetTrafficMonitor.Capture.exe')
    $startup = Get-Item -LiteralPath $runKey
    if ($startup.GetValue($name) -ne ('"{0}" --startup' -f $exe) -or $startup.GetValue('Internet Traffic Monitor')) {
        throw 'Incorrect startup registration after installation.'
    }
    $startMenu = Join-Path ([Environment]::GetFolderPath('CommonPrograms')) "$name.lnk"
    if (-not (Test-Path -LiteralPath $startMenu)) { throw 'The renamed Start menu shortcut is missing.' }

    $app = Start-Process -FilePath $exe -PassThru
    try {
        for ($i = 0; $i -lt 100; $i++) {
            Start-Sleep -Milliseconds 250
            $app.Refresh()
            if ($app.HasExited -or $app.MainWindowTitle -eq $name) { break }
        }
        if ($app.HasExited -or $app.MainWindowTitle -ne $name) { throw "The renamed dashboard did not open after $Step." }
        $desktop = [Windows.Automation.AutomationElement]::FromHandle($app.MainWindowHandle)
        $aboutName = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, 'About')
        $about = $desktop.FindFirst([Windows.Automation.TreeScope]::Descendants, $aboutName)
        if (-not $about) { throw 'About tab is missing.' }
        $about.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        $labelName = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, "Publisher: $publisher")
        $labelVisible = $false
        for ($i = 0; $i -lt 20; $i++) {
            $label = $desktop.FindFirst([Windows.Automation.TreeScope]::Descendants, $labelName)
            if ($label -and -not $label.Current.IsOffscreen) { $labelVisible = $true; break }
            Start-Sleep -Milliseconds 250
        }
        if (-not $labelVisible) { throw 'About did not display the expected publisher.' }
    } finally {
        if (-not $app.HasExited) { Stop-Process -Id $app.Id; $app.WaitForExit() }
    }
    Write-Host "Verified the installer, service, executable and visible About publisher after $Step."
    return $product.PSChildName
}

function Assert-Uninstalled {
    if ((Get-Service $serviceName -ErrorAction SilentlyContinue) -or
        (Test-Path -LiteralPath (Join-Path $appFolder 'InternetTrafficMonitor.exe')) -or
        (Get-Item -LiteralPath $runKey).GetValue($name)) {
        throw 'Uninstall left the application, capture service or startup entry.'
    }
}

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Write-Host "Windows build $([Environment]::OSVersion.Version.Build), $env:PROCESSOR_ARCHITECTURE."
Assert-Branding $Setup

$installer = New-Object -ComObject WindowsInstaller.Installer
$db = $installer.GetType().InvokeMember('OpenDatabase', 'InvokeMethod', $null, $installer, @($OfflineMsi, 0))
foreach ($pair in @{ ProductName = $name; Manufacturer = $publisher; ProductVersion = $version }.GetEnumerator()) {
    $query = "SELECT Value FROM Property WHERE Property = '$($pair.Key)'"
    $view = $db.GetType().InvokeMember('OpenView', 'InvokeMethod', $null, $db, @($query))
    $view.GetType().InvokeMember('Execute', 'InvokeMethod', $null, $view, $null)
    $record = $view.GetType().InvokeMember('Fetch', 'InvokeMethod', $null, $view, $null)
    $value = $record.GetType().InvokeMember('StringData', 'GetProperty', $null, $record, 1)
    if ($value -ne $pair.Value) { throw "Unexpected $($pair.Key) in the Offline MSI." }
    $view.GetType().InvokeMember('Close', 'InvokeMethod', $null, $view, $null)
}

$msi = Join-Path $env:WINDIR 'System32\msiexec.exe'
if ($PreviousOfflineMsi) {
    Invoke-Package $msi @('/i', ('"{0}"' -f (Resolve-Path -LiteralPath $PreviousOfflineMsi).Path), '/qn', '/norestart') 'previous'
    New-Item -Type Directory -Path $oldDataFolder -Force | Out-Null
    'Existing settings' | Set-Content -LiteralPath (Join-Path $oldDataFolder 'upgrade-fixture.txt')
}
Invoke-Package $msi @('/i', ('"{0}"' -f $OfflineMsi), '/qn', '/norestart') 'offline'
$code = Assert-Installed 'Offline MSI'
if ($PreviousOfflineMsi -and ((Test-Path -LiteralPath (Join-Path $oldFolder 'InternetTrafficMonitor.exe')) -or
    (Get-Content -LiteralPath (Join-Path $oldDataFolder 'upgrade-fixture.txt')) -ne 'Existing settings')) {
    throw 'Major upgrade did not replace the old files while keeping local user data.'
}
Invoke-Package $msi @('/x', $code, '/qn', '/norestart') 'offline-uninstall'
Assert-Uninstalled

Invoke-Package $Setup @('/quiet', '/norestart') 'online'
$firstLog = Get-Content -LiteralPath (Join-Path $LogDirectory 'online.log') -Raw
$runtimeAbsent = $firstLog -match 'Detected package: MicrosoftDesktopRuntime, state: Absent'
$runtimeDownload = 'Acquiring package: MicrosoftDesktopRuntime[^\r\n]+download from:'
$runtimeExecute = 'Applying execute package: MicrosoftDesktopRuntime,'
if ($RequireRuntimeAbsent -and -not $runtimeAbsent) { throw 'Expected a guest without a compatible runtime.' }
if ($runtimeAbsent) {
    if ($firstLog -notmatch 'download from: https://builds\.dotnet\.microsoft\.com/.+windowsdesktop-runtime-.+-win-x64\.exe' -or
        $firstLog -notmatch '(?s)Applying execute package: MicrosoftDesktopRuntime,.+Applying execute package: Monitor,') {
        throw 'Setup did not download and install the missing runtime before installing the app.'
    }
    Write-Host 'Verified Microsoft runtime download and install before the app MSI.'
} elseif ($firstLog -notmatch 'Detected package: MicrosoftDesktopRuntime, state: Present' -or
    $firstLog -match $runtimeDownload -or $firstLog -match $runtimeExecute) {
    throw 'Setup did not skip downloading and installing the compatible desktop runtime.'
}
$code = Assert-Installed 'first Online Setup run'
Invoke-Package $msi @('/x', $code, '/qn', '/norestart') 'online-uninstall'
Assert-Uninstalled

Invoke-Package $Setup @('/quiet', '/norestart') 'runtime-present'
$skipLog = Get-Content -LiteralPath (Join-Path $LogDirectory 'runtime-present.log') -Raw
if ($skipLog -notmatch 'Detected package: MicrosoftDesktopRuntime, state: Present' -or
    $skipLog -match $runtimeDownload -or $skipLog -match $runtimeExecute) {
    throw 'Setup downloaded or reinstalled the compatible desktop runtime.'
}
Write-Host 'Verified that the existing compatible runtime needs no download.'
$code = Assert-Installed 'Online Setup with the runtime present'
Invoke-Package $msi @('/x', $code, '/qn', '/norestart') 'final-uninstall'
Assert-Uninstalled
Write-Host 'PASS'
