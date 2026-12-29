[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$SetupPath,
    [Parameter(Mandatory)]
    [string]$MsiPath
)

$ErrorActionPreference = 'Stop'
$expectedPublisher = 'CloudCoreSoft'

function Assert-Publisher {
    param([string]$Field, [string]$Value)

    if ($Value -cne $expectedPublisher) {
        throw "$Field must be exactly '$expectedPublisher'. Found '$Value'."
    }
    Write-Output "Verified $Field = $Value"
}

$setup = Get-Item -LiteralPath $SetupPath
Assert-Publisher "$($setup.Name) CompanyName" $setup.VersionInfo.CompanyName

$installer = $database = $summary = $view = $record = $startupView = $startupRecord = $null
try {
    $msi = (Resolve-Path -LiteralPath $MsiPath).Path
    $installer = New-Object -ComObject WindowsInstaller.Installer
    $database = $installer.GetType().InvokeMember('OpenDatabase', 'InvokeMethod', $null, $installer, @($msi, 0))
    $view = $database.GetType().InvokeMember('OpenView', 'InvokeMethod', $null, $database, @(
        'SELECT `Value` FROM `Property` WHERE `Property` = ''Manufacturer'''
    ))
    $null = $view.GetType().InvokeMember('Execute', 'InvokeMethod', $null, $view, $null)
    $record = $view.GetType().InvokeMember('Fetch', 'InvokeMethod', $null, $view, $null)
    if ($null -eq $record) {
        throw 'MSI Manufacturer is missing.'
    }
    $manufacturer = $record.GetType().InvokeMember('StringData', 'GetProperty', $null, $record, @(1))
    Assert-Publisher 'MSI Manufacturer' $manufacturer

    $summary = $database.GetType().InvokeMember('SummaryInformation', 'GetProperty', $null, $database, @(0))
    $author = $summary.GetType().InvokeMember('Property', 'GetProperty', $null, $summary, @(4))
    Assert-Publisher 'MSI Summary Author' $author

    $startupView = $database.GetType().InvokeMember('OpenView', 'InvokeMethod', $null, $database, @(
        'SELECT `Value` FROM `Registry` WHERE `Root` = 2 AND `Key` = ''Software\Microsoft\Windows\CurrentVersion\Run'' AND `Name` = ''CloudCore SIP Client'''
    ))
    $null = $startupView.GetType().InvokeMember('Execute', 'InvokeMethod', $null, $startupView, $null)
    $startupRecord = $startupView.GetType().InvokeMember('Fetch', 'InvokeMethod', $null, $startupView, $null)
    if (!$startupRecord -or $startupRecord.GetType().InvokeMember('StringData', 'GetProperty', $null, $startupRecord, @(1)) -cne '"[#SipClientExecutable]" --startup') {
        throw 'MSI does not register CloudCore SIP Client to start in the notification area at sign-in.'
    }
    Write-Output 'Verified MSI sign-in startup entry.'
}
finally {
    foreach ($msiView in @($startupView, $view)) {
        if ($msiView) {
            $null = $msiView.GetType().InvokeMember('Close', 'InvokeMethod', $null, $msiView, $null)
        }
    }
    foreach ($comObject in @($startupRecord, $startupView, $summary, $record, $view, $database, $installer)) {
        if ($comObject) {
            [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($comObject)
        }
    }
}
