#Requires -Version 5.1
[CmdletBinding()]
param(
    [string] $AppPath = (Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts\publish\CloudCorePdfPrinter.exe'),
    [string] $SetupPath = (Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts\release\CloudCorePdfPrinter-Setup.exe')
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

foreach ($path in $AppPath, $SetupPath) {
    $file = Get-Item -LiteralPath $path
    $company = $file.VersionInfo.CompanyName
    if ($company -cne 'CloudCoreSoft') {
        throw "Expected CompanyName 'CloudCoreSoft' in '$($file.FullName)', found '$company'."
    }
    Write-Output "Passed: $($file.FullName) has CompanyName CloudCoreSoft."
}

$app = (Get-Item -LiteralPath $AppPath).FullName
$check = Start-Process -FilePath $app -ArgumentList '--verify-about', 'CloudCoreSoft', 'https://cloudcoresoft.com/' -WindowStyle Hidden -PassThru
if (!$check.WaitForExit(20000)) {
    throw "The About publisher check did not exit within 20 seconds."
}
if ($check.ExitCode -ne 0) {
    throw "The compiled About dialog does not have the expected publisher and link (exit $($check.ExitCode))."
}
Write-Output 'Passed: About contains Publisher: CloudCoreSoft and https://cloudcoresoft.com/.'
