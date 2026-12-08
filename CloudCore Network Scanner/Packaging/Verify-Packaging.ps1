[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$AppPath,
    [Parameter(Mandatory)][string]$SetupPath,
    [Parameter(Mandatory)][string]$MsiPath,
    [Parameter(Mandatory)][string]$ProductName,
    [Parameter(Mandatory)][version]$ProductVersion
)

$ErrorActionPreference = 'Stop'

function Assert-Publisher {
    param([string]$Field, [string]$Value)

    if ($Value -cne 'CloudCoreSoft') {
        throw "$Field must be exactly 'CloudCoreSoft'. Found '$Value'."
    }
    Write-Output "Verified $Field = $Value"
}

if (-not ('CloudCoreScannerPackaging.IconResources' -as [type])) {
    Add-Type -Namespace CloudCoreScannerPackaging -Name IconResources -MemberDefinition @'
        [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        public static extern uint ExtractIconEx(string file, int index, System.IntPtr large, System.IntPtr small, uint count);
'@
}

foreach ($path in @($AppPath, $SetupPath)) {
    $file = Get-Item -LiteralPath $path
    $versionInfo = $file.VersionInfo
    Assert-Publisher "$($file.Name) CompanyName" $versionInfo.CompanyName
    if ($versionInfo.ProductName -cne $ProductName -or
        ([version]$versionInfo.FileVersion).ToString(3) -cne $ProductVersion.ToString(3)) {
        throw "$($file.Name) must identify $ProductName $ProductVersion. Found '$($versionInfo.ProductName)' $($versionInfo.FileVersion)."
    }
    $iconCount = [CloudCoreScannerPackaging.IconResources]::ExtractIconEx($file.FullName, -1, [IntPtr]::Zero, [IntPtr]::Zero, 0)
    if ($iconCount -eq 0 -or $iconCount -eq [uint32]::MaxValue) {
        throw "$($file.Name) is missing an embedded icon."
    }
    Write-Output "Verified $($file.Name) product and version, with embedded icon."
}

function Read-MsiValue {
    param($Database, [string]$Query)

    $view = $record = $null
    try {
        $view = $Database.GetType().InvokeMember('OpenView', 'InvokeMethod', $null, $Database, @($Query))
        $null = $view.GetType().InvokeMember('Execute', 'InvokeMethod', $null, $view, $null)
        $record = $view.GetType().InvokeMember('Fetch', 'InvokeMethod', $null, $view, $null)
        if ($null -eq $record) {
            throw "Missing row for MSI query $Query"
        }
        $record.GetType().InvokeMember('StringData', 'GetProperty', $null, $record, @(1))
    } finally {
        if ($view) {
            $null = $view.GetType().InvokeMember('Close', 'InvokeMethod', $null, $view, $null)
        }
        foreach ($comObject in @($record, $view)) {
            if ($comObject) {
                [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($comObject)
            }
        }
    }
}

$installer = $database = $summary = $null
try {
    $msi = (Resolve-Path -LiteralPath $MsiPath).Path
    $installer = New-Object -ComObject WindowsInstaller.Installer
    $database = $installer.GetType().InvokeMember('OpenDatabase', 'InvokeMethod', $null, $installer, @($msi, 0))
    Assert-Publisher 'MSI Manufacturer' (Read-MsiValue $database 'SELECT `Value` FROM `Property` WHERE `Property` = ''Manufacturer''')
    $msiProduct = Read-MsiValue $database 'SELECT `Value` FROM `Property` WHERE `Property` = ''ProductName'''
    $msiVersion = Read-MsiValue $database 'SELECT `Value` FROM `Property` WHERE `Property` = ''ProductVersion'''
    if ($msiProduct -cne $ProductName -or ([version]$msiVersion).ToString(3) -cne $ProductVersion.ToString(3)) {
        throw "The MSI must identify $ProductName $ProductVersion. Found '$msiProduct' $msiVersion."
    }

    $summary = $database.GetType().InvokeMember('SummaryInformation', 'GetProperty', $null, $database, @(0))
    Assert-Publisher 'MSI Summary Author' ($summary.GetType().InvokeMember('Property', 'GetProperty', $null, $summary, @(4)))

    $fileNameField = Read-MsiValue $database 'SELECT `FileName` FROM `File` WHERE `File` = ''ScannerExecutable'''
    $fileName = ($fileNameField -split '\|', 2)[-1]
    if ($fileName -cne 'CloudCoreNetworkScanner.exe') {
        throw "The MSI must install CloudCoreNetworkScanner.exe. Found '$fileName'."
    }
    Write-Output "Verified MSI executable name = $fileName"

    $shortcutName = Read-MsiValue $database 'SELECT `Name` FROM `Shortcut` WHERE `Shortcut` = ''ScannerStartMenu'''
    $shortcutIcon = Read-MsiValue $database 'SELECT `Icon_` FROM `Shortcut` WHERE `Shortcut` = ''ScannerStartMenu'''
    $arpIcon = Read-MsiValue $database 'SELECT `Value` FROM `Property` WHERE `Property` = ''ARPPRODUCTICON'''
    $null = Read-MsiValue $database 'SELECT `Name` FROM `Icon` WHERE `Name` = ''ScannerShortcut.exe'''
    if (($shortcutName -split '\|', 2)[-1] -cne $ProductName -or $shortcutIcon -cne 'ScannerShortcut.exe' -or $arpIcon -cne $shortcutIcon) {
        throw 'MSI shortcut name or icon registration is incorrect.'
    }
    Write-Output 'Verified MSI product, version, shortcut, and icon registration.'
} finally {
    foreach ($comObject in @($summary, $database, $installer)) {
        if ($comObject) {
            [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($comObject)
        }
    }
}
