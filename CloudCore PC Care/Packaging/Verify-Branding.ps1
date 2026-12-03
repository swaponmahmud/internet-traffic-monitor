[CmdletBinding()]
param([Parameter(Mandatory)][string]$SmokeExecutable)

$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent $PSScriptRoot
$repository = Split-Path -Parent $project
[xml]$product = Get-Content -LiteralPath (Join-Path $project 'Product.props') -Raw
$version = $product.Project.PropertyGroup.PcCareVersion
$artifacts = Join-Path $repository 'artifacts\cloudcore-pc-care'
$app = Join-Path $artifacts "publish\$version\CloudCorePcCare.exe"
$setup = Join-Path $artifacts "installer\CloudCorePcCare-Setup-$version-x64.exe"
$msi = Join-Path $artifacts "installer\CloudCorePcCare-$version-x64.msi"

& (Resolve-Path -LiteralPath $SmokeExecutable).Path --verify-packaged-icons $app $setup
if ($LASTEXITCODE -ne 0) { throw "Native icon verification failed (exit $LASTEXITCODE)." }

function Get-InstallerText {
    param($Database, [string]$Query)
    $view = $Database.GetType().InvokeMember('OpenView', 'InvokeMethod', $null, $Database, @($Query))
    try {
        $null = $view.GetType().InvokeMember('Execute', 'InvokeMethod', $null, $view, @())
        $record = $view.GetType().InvokeMember('Fetch', 'InvokeMethod', $null, $view, @())
        if ($null -eq $record) { throw "No matching data in MSI: $Query" }
        $record.GetType().InvokeMember('StringData', 'GetProperty', $null, $record, @(1))
    } finally {
        $null = $view.GetType().InvokeMember('Close', 'InvokeMethod', $null, $view, @())
    }
}

$windowsInstaller = New-Object -ComObject WindowsInstaller.Installer
$database = $windowsInstaller.GetType().InvokeMember('OpenDatabase', 'InvokeMethod', $null, $windowsInstaller,
    @((Resolve-Path -LiteralPath $msi).Path, 0))
$arpIcon = Get-InstallerText $database 'SELECT `Value` FROM `Property` WHERE `Property` = ''ARPPRODUCTICON'''
$shortcutIcon = Get-InstallerText $database 'SELECT `Icon_` FROM `Shortcut` WHERE `Shortcut` = ''AppStartMenu'''
$icon = Get-InstallerText $database 'SELECT `Name` FROM `Icon` WHERE `Name` = ''CloudCoreApp.exe'''
if ($arpIcon -cne $icon -or $shortcutIcon -cne $icon) {
    throw 'The MSI app listing and Start menu shortcut must both reference the embedded application icon.'
}
Write-Output 'PASS: the MSI references the application icon in the app listing and Start menu.'
