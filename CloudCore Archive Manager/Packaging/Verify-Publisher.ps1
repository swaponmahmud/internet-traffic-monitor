[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$AppPath,
    [Parameter(Mandatory)][string]$SetupPath,
    [switch]$VisibleAbout
)

$ErrorActionPreference = 'Stop'
$publisher = 'CloudCoreSoft'
$app = Get-Item -LiteralPath $AppPath
foreach ($file in @($app, (Get-Item -LiteralPath $SetupPath))) {
    # Inno may pad fixed-width version resource strings with spaces.
    $company = ([string]$file.VersionInfo.CompanyName).TrimEnd(' ')
    if ($company -cne $publisher) {
        throw "$($file.Name) CompanyName is '$company'. Expected '$publisher'."
    }
    Write-Output "Verified $($file.Name) CompanyName = $company"
}

if (-not $VisibleAbout) { return }

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$process = Start-Process -FilePath $app.FullName -ArgumentList '--about' -WorkingDirectory $app.DirectoryName -PassThru
try {
    $root = [Windows.Automation.AutomationElement]::RootElement
    $owner = [Windows.Automation.PropertyCondition]::new(
        [Windows.Automation.AutomationElement]::ProcessIdProperty, $process.Id)
    $labelId = [Windows.Automation.PropertyCondition]::new(
        [Windows.Automation.AutomationElement]::AutomationIdProperty, 'PublisherLabel')
    $deadline = [Diagnostics.Stopwatch]::StartNew()
    do {
        $process.Refresh()
        if ($process.HasExited) {
            throw "The app exited before showing About (exit $($process.ExitCode))."
        }
        foreach ($window in $root.FindAll([Windows.Automation.TreeScope]::Children, $owner)) {
            $label = $window.FindFirst([Windows.Automation.TreeScope]::Descendants, $labelId)
            if ($label -and -not $label.Current.IsOffscreen) {
                if ($label.Current.Name -cne "Publisher: $publisher") {
                    throw "Unexpected visible About publisher: $($label.Current.Name)"
                }
                Write-Output "Verified visible About label '$($label.Current.Name)'"
                return
            }
        }
        Start-Sleep -Milliseconds 150
    } while ($deadline.Elapsed.TotalSeconds -lt 20)
    throw 'Could not find the visible About publisher label.'
} finally {
    if (-not $process.HasExited) {
        $null = $process.CloseMainWindow()
        if (-not $process.WaitForExit(3000)) { $process.Kill() }
    }
    $process.Dispose()
}
