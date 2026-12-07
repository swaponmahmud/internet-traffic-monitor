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

$installer = $database = $summary = $view = $record = $null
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
}
finally {
    if ($view) {
        $null = $view.GetType().InvokeMember('Close', 'InvokeMethod', $null, $view, $null)
    }
    foreach ($comObject in @($summary, $record, $view, $database, $installer)) {
        if ($comObject) {
            [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($comObject)
        }
    }
}
