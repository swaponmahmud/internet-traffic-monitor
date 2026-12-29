[CmdletBinding()]
param([string] $DotNet)

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$repositoryRoot = Split-Path -Parent $projectRoot
$appProject = Join-Path $projectRoot 'CloudCorePdfPrinter.csproj'
[xml] $appMetadata = Get-Content -LiteralPath $appProject -Raw
$version = $appMetadata.Project.PropertyGroup.Version
$company = $appMetadata.Project.PropertyGroup.Company
$product = $appMetadata.Project.PropertyGroup.Product
if ($version -notmatch '^\d+\.\d+\.\d+$' -or $company -cne 'CloudCoreSoft' -or
    $product -cne 'CloudCore PDF Printer') {
    throw 'The application project must specify its release version, CloudCoreSoft company, and CloudCore PDF Printer product.'
}

$localSdk = Join-Path $repositoryRoot '.sdk\dotnet.exe'
$localPackages = Join-Path $repositoryRoot '.sdk\packages'
if (-not $DotNet) {
    $DotNet = if (Test-Path -LiteralPath $localSdk) { $localSdk } else { 'dotnet' }
}

# The SHA-512 comes from Microsoft's immutable 10.0 release metadata:
# https://dotnetcli.blob.core.windows.net/dotnet/release-metadata/10.0/releases.json
$setupName = 'CloudCorePdfPrinter-Setup.exe'
$runtimeVersion = '10.0.15'
$runtimeSize = 60066584
$runtimeHash = 'f838960962172f1a769c49fa600e6f60f56f8d08a28e3cb878890ffc2e3a7a2e1b65697588e23efa767b8b8e8523ec01f55e875120507dde16d9a0869102dab3'

function Invoke-DotNet([string[]] $Arguments) {
    & $DotNet @Arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($Arguments[0]) failed with exit code $LASTEXITCODE." }
}

function Get-WithName([string] $Directory, [string] $Name) {
    $matches = @(Get-ChildItem -LiteralPath $Directory -Filter $Name -File -Recurse)
    if ($matches.Count -ne 1) { throw "Expected exactly one $Name in $Directory." }
    return $matches[0].FullName
}

function Read-MsiValue([string] $Path, [string] $Query) {
    $installer = New-Object -ComObject WindowsInstaller.Installer
    $database = $installer.GetType().InvokeMember('OpenDatabase', 'InvokeMethod', $null, $installer, @($Path, 0))
    $view = $database.GetType().InvokeMember('OpenView', 'InvokeMethod', $null, $database, @($Query))
    try {
        $null = $view.GetType().InvokeMember('Execute', 'InvokeMethod', $null, $view, $null)
        $record = $view.GetType().InvokeMember('Fetch', 'InvokeMethod', $null, $view, $null)
        if (-not $record) { throw "The MSI did not contain an expected installer record: $Query" }
        return $record.GetType().InvokeMember('StringData', 'GetProperty', $null, $record, 1)
    }
    finally {
        $null = $view.GetType().InvokeMember('Close', 'InvokeMethod', $null, $view, $null)
    }
}

$stage = Join-Path $projectRoot ('artifacts\build\' + [guid]::NewGuid().ToString('N'))
$publish = Join-Path $stage 'publish'
$msiOutput = Join-Path $stage 'msi'
$setupOutput = Join-Path $stage 'setup'
$release = Join-Path $projectRoot 'artifacts\release'
$releaseApp = Join-Path $projectRoot 'artifacts\publish'
$previousCache = $env:NUGET_PACKAGES
try {
    $restoreOptions = @()
    if (-not $env:NUGET_PACKAGES -and (Test-Path -LiteralPath $localPackages)) {
        $env:NUGET_PACKAGES = $localPackages
        $restoreOptions = @('--source', $localPackages)
    }
    $appOptions = @('-r', 'win-x64', '-p:SelfContained=false', '-p:PublishSingleFile=true')
    Invoke-DotNet (@('restore', $appProject) + $appOptions + $restoreOptions)
    Invoke-DotNet (@('publish', $appProject, '-c', 'Release', '--no-restore', '-o', $publish,
        '-p:DebugType=None', '-p:DebugSymbols=false') + $appOptions)
    $runtimeConfigPath = Join-Path $projectRoot 'bin\Release\net10.0-windows\win-x64\CloudCorePdfPrinter.runtimeconfig.json'
    $runtimeConfig = Get-Content -LiteralPath $runtimeConfigPath -Raw | ConvertFrom-Json
    $framework = $runtimeConfig.runtimeOptions.frameworks | Where-Object name -eq 'Microsoft.WindowsDesktop.App'
    if ($framework.version -ne '10.0.0') { throw 'The published application must target .NET Desktop Runtime 10.0.0.' }

    $metadata = @("-p:ReleaseVersion=$version", "-p:Company=$company", "-p:ProductName=$product", "-p:RuntimeMinimum=$($framework.version)")
    $msiProject = Join-Path $PSScriptRoot 'CloudCorePdfPrinter.Installer.wixproj'
    $msiOptions = $metadata + @("-p:AppPayloadDirectory=$publish", "-p:IntermediateOutputPath=$stage/msi-obj/")
    Invoke-DotNet (@('restore', $msiProject) + $restoreOptions + $msiOptions)
    Invoke-DotNet (@('build', $msiProject, '-c', 'Release', '--no-restore', '-o', $msiOutput) + $msiOptions)
    $msi = Get-WithName $msiOutput 'CloudCorePdfPrinter.msi'

    $setupProject = Join-Path $PSScriptRoot 'CloudCorePdfPrinter.Setup.wixproj'
    $setupOptions = $metadata + @("-p:AppInstaller=$msi", "-p:IntermediateOutputPath=$stage/setup-obj/",
        "-p:RuntimeVersion=$runtimeVersion", "-p:RuntimePayloadSize=$runtimeSize", "-p:RuntimePayloadHash=$runtimeHash")
    Invoke-DotNet (@('restore', $setupProject) + $restoreOptions + $setupOptions)
    Invoke-DotNet (@('build', $setupProject, '-c', 'Release', '--no-restore', '-o', $setupOutput) + $setupOptions)
    $setup = Get-WithName $setupOutput $setupName
}
finally {
    $env:NUGET_PACKAGES = $previousCache
}

$app = Join-Path $publish 'CloudCorePdfPrinter.exe'
foreach ($exe in @($app, $setup)) {
    $actualCompany = (Get-Item -LiteralPath $exe).VersionInfo.CompanyName
    if ($actualCompany -cne $company) { throw "Unexpected executable publisher '$actualCompany' in $exe." }
}
$manufacturer = Read-MsiValue $msi 'SELECT `Value` FROM `Property` WHERE `Property` = ''Manufacturer'''
if ($manufacturer -cne $company) { throw "Unexpected manufacturer in $msi." }
$appFileName = (Read-MsiValue $msi 'SELECT `FileName` FROM `File` WHERE `File` = ''PrinterExe''').Split('|')[-1]
$scriptFileName = (Read-MsiValue $msi 'SELECT `FileName` FROM `File` WHERE `File` = ''PrinterQueueScript''').Split('|')[-1]
if ($appFileName -cne 'CloudCorePdfPrinter.exe' -or $scriptFileName -cne 'PrinterQueue.ps1') {
    throw "Unexpected MSI install filenames: '$appFileName' and '$scriptFileName'."
}
Write-Output "Verified publisher in $setupName, CloudCorePdfPrinter.exe and CloudCorePdfPrinter.msi: $company"
Write-Output "Verified MSI install filenames: $appFileName and $scriptFileName"

$null = New-Item -ItemType Directory -Path $release, $releaseApp -Force
$setupPath = Join-Path $release $setupName
$appPath = Join-Path $releaseApp 'CloudCorePdfPrinter.exe'
Copy-Item -LiteralPath $setup -Destination $setupPath -Force
Copy-Item -LiteralPath $app -Destination $appPath -Force
Get-Item -LiteralPath $setupPath, $appPath | Select-Object FullName, Length
