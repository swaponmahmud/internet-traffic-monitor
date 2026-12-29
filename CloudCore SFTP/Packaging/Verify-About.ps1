[CmdletBinding()]
param([Parameter(Mandatory)][string]$AppExe)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes

function Wait-ForElement([string]$Description, [scriptblock]$Find) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        if ($process.HasExited) { throw "CloudCore SFTP exited with code $($process.ExitCode) while waiting for $Description." }
        $element = & $Find
        if ($null -ne $element) { return $element }
        Start-Sleep -Milliseconds 150
    } while ($timer.Elapsed.TotalSeconds -lt 15)
    throw "Timed out waiting for $Description."
}

function Find-NamedElement($Parent, $Property, [string]$Value) {
    $condition = [Windows.Automation.PropertyCondition]::new($Property, $Value)
    $Parent.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)
}

$exe = (Resolve-Path -LiteralPath $AppExe).Path
$process = Start-Process -FilePath $exe -WorkingDirectory (Split-Path -Parent $exe) -PassThru
try {
    $main = Wait-ForElement 'the main window' {
        $process.Refresh()
        if ($process.MainWindowHandle -ne [IntPtr]::Zero) {
            [Windows.Automation.AutomationElement]::FromHandle($process.MainWindowHandle)
        }
    }
    $id = [Windows.Automation.AutomationElement]::AutomationIdProperty
    $button = Wait-ForElement 'the About button' { Find-NamedElement $main $id 'AboutButton' }
    if ($button.Current.IsOffscreen) { throw 'The About button is not visible.' }
    $button.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()

    $root = [Windows.Automation.AutomationElement]::RootElement
    $about = Wait-ForElement 'the About window' {
        $processId = [Windows.Automation.PropertyCondition]::new(
            [Windows.Automation.AutomationElement]::ProcessIdProperty, $process.Id)
        $title = [Windows.Automation.PropertyCondition]::new(
            [Windows.Automation.AutomationElement]::NameProperty, 'About CloudCore SFTP')
        $condition = [Windows.Automation.AndCondition]::new([Windows.Automation.Condition[]]@($processId, $title))
        $dialog = $root.FindFirst([Windows.Automation.TreeScope]::Children, $condition)
        if ($null -eq $dialog) {
            $dialog = $main.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)
        }
        $dialog
    }
    $publisher = Wait-ForElement 'the publisher label' { Find-NamedElement $about $id 'PublisherText' }
    if ($publisher.Current.IsOffscreen -or $publisher.Current.Name -cne 'Publisher: CloudCoreSoft') {
        throw 'The About window must visibly display Publisher: CloudCoreSoft.'
    }
    $website = Find-NamedElement $about ([Windows.Automation.AutomationElement]::NameProperty) 'https://cloudcoresoft.com/'
    if (-not $website -or $website.Current.IsOffscreen) { throw 'The CloudCoreSoft website link is missing.' }
    Write-Output 'Verified visible About publisher and website link.'
    $about.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close()
}
finally {
    if (-not $process.HasExited) {
        $null = $process.CloseMainWindow()
        if (-not $process.WaitForExit(3000)) { $process.Kill() }
    }
    $process.Dispose()
}
