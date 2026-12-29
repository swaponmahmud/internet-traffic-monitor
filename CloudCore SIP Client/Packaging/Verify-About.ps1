[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $AppExecutable
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes

$exe = Get-Item -LiteralPath $AppExecutable
if ($exe.Name -cne 'CloudCoreSipClient.exe' -or $exe.VersionInfo.CompanyName -cne 'CloudCoreSoft') {
    throw 'The executable CompanyName must be CloudCoreSoft.'
}

function Wait-ForElement {
    param(
        [scriptblock] $Find,
        [string] $Description
    )

    $timer = [System.Diagnostics.Stopwatch]::StartNew()
    do {
        $element = & $Find
        if ($null -ne $element) {
            return $element
        }

        Start-Sleep -Milliseconds 150
    } while ($timer.Elapsed.TotalSeconds -lt 30)

    throw "Could not find $Description in the running application."
}

function Find-ByAutomationId {
    param($Window, [string] $Id, [Windows.Automation.Condition] $ScopeFilter)

    $condition = [Windows.Automation.PropertyCondition]::new(
        [Windows.Automation.AutomationElement]::AutomationIdProperty, $Id)
    if ($null -ne $ScopeFilter) {
        $condition = [Windows.Automation.AndCondition]::new([Windows.Automation.Condition[]]@($condition, $ScopeFilter))
    }
    $Window.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)
}

$process = Start-Process -FilePath $exe.FullName -ArgumentList '--no-autoconnect' -WorkingDirectory $exe.DirectoryName -PassThru
$aboutWindow = $null
try {
    $root = [Windows.Automation.AutomationElement]::RootElement
    $processCondition = [Windows.Automation.PropertyCondition]::new(
        [Windows.Automation.AutomationElement]::ProcessIdProperty, $process.Id)
    $main = Wait-ForElement -Description 'the main window' -Find {
        $process.Refresh()
        if ($process.HasExited) {
            throw "The application exited before creating a window (exit code $($process.ExitCode))."
        }
        if ($process.MainWindowHandle -ne [IntPtr]::Zero) {
            [Windows.Automation.AutomationElement]::FromHandle($process.MainWindowHandle)
            return
        }
        $name = [Windows.Automation.PropertyCondition]::new(
            [Windows.Automation.AutomationElement]::NameProperty, 'CloudCore SIP Client')
        $condition = [Windows.Automation.AndCondition]::new([Windows.Automation.Condition[]]@($processCondition, $name))
        $root.FindFirst([Windows.Automation.TreeScope]::Children, $condition)
    }
    $gear = Wait-ForElement -Description 'the settings gear' -Find { Find-ByAutomationId $main SipSettingsToggle }
    $gear.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    $aboutItem = Wait-ForElement -Description 'the About item in the gear menu' -Find {
        Find-ByAutomationId $root OpenAbout $processCondition
    }
    if ($aboutItem.Current.IsOffscreen) {
        throw 'The gear menu must visibly display its About item.'
    }
    $aboutItem.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()

    $aboutWindow = Wait-ForElement -Description 'the About window' -Find {
        $name = [Windows.Automation.PropertyCondition]::new(
            [Windows.Automation.AutomationElement]::NameProperty, 'About CloudCore SIP Client')
        $condition = [Windows.Automation.AndCondition]::new([Windows.Automation.Condition[]]@($processCondition, $name))
        $dialog = $root.FindFirst([Windows.Automation.TreeScope]::Children, $condition)
        if ($null -eq $dialog) {
            $dialog = $main.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)
        }
        $dialog
    }
    $publisher = Wait-ForElement -Description 'the publisher label' -Find { Find-ByAutomationId $aboutWindow AboutPublisher }
    if ($publisher.Current.IsOffscreen -or $publisher.Current.Name -cne 'Publisher: CloudCoreSoft') {
        throw 'The About window must visibly display Publisher: CloudCoreSoft.'
    }

    Write-Output 'Verified the visible About publisher and the executable CompanyName.'
}
finally {
    try {
        if ($aboutWindow) {
            $aboutWindow.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close()
        }
        if (!$process.HasExited) {
            $null = $process.CloseMainWindow()
            $null = $process.WaitForExit(3000)
        }
    }
    catch {
        Write-Verbose "Closing the verification UI failed: $_"
    }
    finally {
        try {
            if (!$process.HasExited) {
                $process.Kill()
            }
        }
        catch {
            Write-Verbose "Stopping the verification process failed: $_"
        }
        finally {
            $process.Dispose()
        }
    }
}
