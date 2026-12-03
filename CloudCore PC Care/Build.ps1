[CmdletBinding()]
param([switch]$SkipMsiIceValidation)

$ErrorActionPreference = 'Stop'
$repository = Split-Path -Parent $PSScriptRoot
$localDotnet = Join-Path $repository '.sdk\dotnet.exe'
$dotnet = if (Test-Path -LiteralPath $localDotnet) { $localDotnet } else { (Get-Command dotnet -CommandType Application).Source }
$localPackages = Join-Path $repository '.sdk\packages'
$previousPackages = $env:NUGET_PACKAGES
$app = Join-Path $PSScriptRoot 'CloudCorePcCare.csproj'
$packaging = Join-Path $PSScriptRoot 'Packaging'
[xml]$product = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Product.props') -Raw
$version = $product.Project.PropertyGroup.PcCareVersion
$name = $product.Project.PropertyGroup.PcCareProduct
$minimumRuntime = $product.Project.PropertyGroup.PcCareMinimumRuntime
$artifacts = Join-Path $repository 'artifacts\cloudcore-pc-care'
$publish = Join-Path $artifacts "publish\$version"
$installer = Join-Path $artifacts 'installer'
$installerWork = Join-Path $artifacts "installer-build\$version"
$appExe = Join-Path $publish 'CloudCorePcCare.exe'
$msi = Join-Path $installer "CloudCorePcCare-$version-x64.msi"
$setup = Join-Path $installer "CloudCorePcCare-Setup-$version-x64.exe"

function Invoke-BuildStep {
    param([string]$Name, [string[]]$Arguments)

    & $dotnet @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Name failed with exit code $LASTEXITCODE." }
}

try {
    if (Test-Path -LiteralPath $localPackages) { $env:NUGET_PACKAGES = $localPackages }
    New-Item -ItemType Directory -Force -Path $publish, $installer | Out-Null
    # The offline package cache can be used on machines without NuGet access.
    $buildOptions = @('-c', 'Release', '-p:RestoreIgnoreFailedSources=true')
    Invoke-BuildStep 'Application publish' (@('publish', $app, '-r', 'win-x64',
        '--self-contained', 'false', '-o', $publish, '-p:DebugType=None', '-p:DebugSymbols=false') + $buildOptions)
    $runtimeConfig = Get-Content -LiteralPath (Join-Path $publish 'CloudCorePcCare.runtimeconfig.json') -Raw | ConvertFrom-Json
    $frameworks = $runtimeConfig.runtimeOptions.frameworks
    foreach ($frameworkName in @('Microsoft.NETCore.App', 'Microsoft.WindowsDesktop.App')) {
        $framework = $frameworks | Where-Object name -CEQ $frameworkName
        if ($framework.version -cne $minimumRuntime -or $runtimeConfig.runtimeOptions.rollForward -cne 'LatestPatch') {
            throw "Published $frameworkName requirements differ from the installer prerequisite."
        }
    }
    $msiOptions = @('build', (Join-Path $packaging 'CloudCorePcCare.Installer.wixproj'),
        '-o', $installer, "-p:IntermediateOutputPath=$(Join-Path $installerWork 'msi')/", "-p:AppPayloadDirectory=$publish")
    if ($SkipMsiIceValidation) { $msiOptions += '-p:SuppressValidation=true' }
    Invoke-BuildStep 'MSI build' ($msiOptions + $buildOptions)
    Invoke-BuildStep 'Installer bundle build' (@('build', (Join-Path $packaging 'Online\CloudCorePcCare.Bundle.wixproj'),
        '-o', $installer, "-p:IntermediateOutputPath=$(Join-Path $installerWork 'bundle')/", "-p:AppInstaller=$msi") + $buildOptions)

    foreach ($path in @($appExe, $setup)) {
        $metadata = (Get-Item -LiteralPath $path).VersionInfo
        if ($metadata.CompanyName -cne 'CloudCoreSoft' -or $metadata.ProductName -cne $name) {
            throw "Unexpected executable publisher or product metadata in $path."
        }
    }

    $windowsInstaller = New-Object -ComObject WindowsInstaller.Installer
    $msiPath = (Resolve-Path -LiteralPath $msi).Path
    $database = $windowsInstaller.GetType().InvokeMember('OpenDatabase', 'InvokeMethod', $null, $windowsInstaller, @($msiPath, 0))
    $query = 'SELECT `Value` FROM `Property` WHERE `Property` = ''Manufacturer'''
    $view = $database.GetType().InvokeMember('OpenView', 'InvokeMethod', $null, $database, @($query))
    $null = $view.GetType().InvokeMember('Execute', 'InvokeMethod', $null, $view, @())
    $record = $view.GetType().InvokeMember('Fetch', 'InvokeMethod', $null, $view, @())
    $manufacturer = $record.GetType().InvokeMember('StringData', 'GetProperty', $null, $record, @(1))
    if ($manufacturer -cne 'CloudCoreSoft') { throw "Unexpected MSI manufacturer: $manufacturer." }

    Write-Output 'PASS app, MSI, and installer executable publisher metadata is CloudCoreSoft.'
    Get-Item -LiteralPath $appExe, $msi, $setup | Select-Object FullName, Length
} finally {
    $env:NUGET_PACKAGES = $previousPackages
}
