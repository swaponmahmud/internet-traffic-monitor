[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$AppExe,
    [Parameter(Mandatory)][string]$SetupExe,
    [Parameter(Mandatory)][string]$MsiFile
)
$ErrorActionPreference = 'Stop'

function Assert-Publisher([string]$Field, [string]$Value) {
    if ($Value -cne 'CloudCoreSoft') { throw "$Field must be CloudCoreSoft. Found '$Value'." }
    Write-Output "$Field = $Value"
}

Assert-Publisher 'Application CompanyName' (Get-Item -LiteralPath $AppExe).VersionInfo.CompanyName
Assert-Publisher 'Setup CompanyName' (Get-Item -LiteralPath $SetupExe).VersionInfo.CompanyName

$installer = $database = $view = $record = $summary = $fileView = $fileRecord = $null
try {
    $msi = (Resolve-Path -LiteralPath $MsiFile).Path
    $installer = New-Object -ComObject WindowsInstaller.Installer
    $database = $installer.GetType().InvokeMember('OpenDatabase', 'InvokeMethod', $null, $installer, @($msi, 0))
    $query = 'SELECT `Value` FROM `Property` WHERE `Property` = ''Manufacturer'''
    $view = $database.GetType().InvokeMember('OpenView', 'InvokeMethod', $null, $database, @($query))
    $null = $view.GetType().InvokeMember('Execute', 'InvokeMethod', $null, $view, $null)
    $record = $view.GetType().InvokeMember('Fetch', 'InvokeMethod', $null, $view, $null)
    Assert-Publisher 'MSI Manufacturer' ($record.GetType().InvokeMember('StringData', 'GetProperty', $null, $record, @(1)))
    $summary = $database.GetType().InvokeMember('SummaryInformation', 'GetProperty', $null, $database, @(0))
    Assert-Publisher 'MSI summary author' ($summary.GetType().InvokeMember('Property', 'GetProperty', $null, $summary, @(4)))

    $fileQuery = 'SELECT `FileName` FROM `File` WHERE `File` = ''AppExe'''
    $fileView = $database.GetType().InvokeMember('OpenView', 'InvokeMethod', $null, $database, @($fileQuery))
    $null = $fileView.GetType().InvokeMember('Execute', 'InvokeMethod', $null, $fileView, $null)
    $fileRecord = $fileView.GetType().InvokeMember('Fetch', 'InvokeMethod', $null, $fileView, $null)
    if (-not $fileRecord) { throw 'MSI is missing the application executable.' }
    $installerName = $fileRecord.GetType().InvokeMember('StringData', 'GetProperty', $null, $fileRecord, @(1))
    $expectedName = Split-Path -Leaf $AppExe
    if (($installerName -split '\|')[-1] -cne $expectedName) {
        throw "MSI must install '$expectedName'. The file table specifies '$installerName'."
    }
    Write-Output "MSI executable name = $expectedName"
}
finally {
    foreach ($openView in @($fileView, $view)) {
        if ($openView) { $null = $openView.GetType().InvokeMember('Close', 'InvokeMethod', $null, $openView, $null) }
    }
    foreach ($object in @($fileRecord, $fileView, $summary, $record, $view, $database, $installer)) {
        if ($object) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($object) }
    }
}
