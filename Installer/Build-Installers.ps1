[CmdletBinding()]
param([string]$DotNet = 'dotnet')

$ErrorActionPreference = 'Stop'
$DotNet = (Get-Command $DotNet -CommandType Application).Source

function Invoke-DotNet([string[]]$Arguments) {
    & $DotNet @Arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($Arguments[0]) failed with exit code $LASTEXITCODE." }
}

$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$productSource = Join-Path $PSScriptRoot 'Product.wxs'
$msiProject = Join-Path $PSScriptRoot 'InternetTrafficMonitor.Installer.wixproj'
$bundleProject = Join-Path $PSScriptRoot 'Online\InternetTrafficMonitor.Bundle.wixproj'
$appProject = Join-Path $root 'InternetTrafficMonitor\InternetTrafficMonitor.csproj'
$captureProject = Join-Path $root 'InternetTrafficMonitor.Service\InternetTrafficMonitor.Service.csproj'
$namespace = 'http://wixtoolset.org/schemas/v4/wxs'
[xml]$product = Get-Content -LiteralPath $productSource -Raw
$ns = [Xml.XmlNamespaceManager]::new($product.NameTable)
$ns.AddNamespace('w', $namespace)
[xml]$brand = Get-Content -LiteralPath (Join-Path $root 'InternetTrafficMonitor.Core\Brand.props') -Raw
$version = $brand.Project.PropertyGroup.Version
$runtimeVersion = $product.SelectSingleNode('//*[local-name()="DotNetCompatibilityCheck"]').GetAttribute('Version')

$artifacts = Join-Path $root 'artifacts'
$release = Join-Path $artifacts "release-$version"
$stage = Join-Path $release ('installer-build\' + [Guid]::NewGuid().ToString('N'))
$setup = Join-Path $artifacts 'setup'
New-Item -ItemType Directory -Path $stage, $setup -Force | Out-Null

$offlineApp = Join-Path $stage 'offline-app'
$offlineCapture = Join-Path $stage 'offline-capture'
$slimApp = Join-Path $stage 'slim-app'
$slimCapture = Join-Path $stage 'slim-capture'
$publishOptions = @('-c', 'Release', '-r', 'win-x64', "-p:RuntimeFrameworkVersion=$runtimeVersion")
foreach ($mode in @('offline', 'slim')) {
    $selfContained = if ($mode -eq 'offline') { 'true' } else { 'false' }
    $buildPath = Join-Path $stage "$mode-build"
    $modeOptions = $publishOptions + @('--self-contained', $selfContained, '--artifacts-path', $buildPath)
    Invoke-DotNet (@('publish', $appProject, '-o', (Join-Path $stage "$mode-app")) + $modeOptions)
    Invoke-DotNet (@('publish', $captureProject, '-o', (Join-Path $stage "$mode-capture")) + $modeOptions)
}

# Store identical files once in the offline cabinet. DuplicateFiles restores the
# service's private copy at install time, preserving the two application layouts.
$desktopGroup = $product.SelectSingleNode('//w:ComponentGroup[@Id="DesktopFiles"]', $ns)
$captureGroup = $product.SelectSingleNode('//w:ComponentGroup[@Id="CaptureFiles"]', $ns)
$desktopFiles = $desktopGroup.SelectSingleNode('w:Files', $ns)
$captureFiles = $captureGroup.SelectSingleNode('w:Files', $ns)
$sha256 = [Security.Cryptography.SHA256]::Create()
$sharedCount = 0
try {
    foreach ($file in Get-ChildItem -LiteralPath $offlineApp -File | Sort-Object Name) {
        if ($file.Name -in @('InternetTrafficMonitor.exe', 'InternetTrafficMonitor.Capture.exe')) { continue }
        $captureFilePath = Join-Path $offlineCapture $file.Name
        if (-not (Test-Path -LiteralPath $captureFilePath -PathType Leaf)) { continue }
        $captureFile = Get-Item -LiteralPath $captureFilePath
        if ($file.Length -ne $captureFile.Length -or
            (Get-FileHash -LiteralPath $file.FullName).Hash -ne (Get-FileHash -LiteralPath $captureFile.FullName).Hash) {
            continue
        }

        $desktopSource = '!(bindpath.App)' + $file.Name
        $captureSource = '!(bindpath.Capture)' + $captureFile.Name
        $excludeDesktop = $product.CreateElement('Exclude', $namespace)
        $excludeDesktop.SetAttribute('Files', $desktopSource)
        [void]$desktopFiles.AppendChild($excludeDesktop)
        $excludeCapture = $product.CreateElement('Exclude', $namespace)
        $excludeCapture.SetAttribute('Files', $captureSource)
        [void]$captureFiles.AppendChild($excludeCapture)

        $nameBytes = [Text.Encoding]::UTF8.GetBytes($file.Name.ToUpperInvariant())
        $id = [BitConverter]::ToString($sha256.ComputeHash($nameBytes)).Replace('-', '').Substring(0, 24)
        $component = $product.CreateElement('Component', $namespace)
        $component.SetAttribute('Id', "SharedComponent_$id")
        $component.SetAttribute('Guid', '*')
        [void]$desktopGroup.AppendChild($component)
        $payloadFile = $product.CreateElement('File', $namespace)
        $payloadFile.SetAttribute('Id', "SharedFile_$id")
        $payloadFile.SetAttribute('Name', $file.Name)
        $payloadFile.SetAttribute('Source', $desktopSource)
        $payloadFile.SetAttribute('KeyPath', 'yes')
        [void]$component.AppendChild($payloadFile)
        $copy = $product.CreateElement('CopyFile', $namespace)
        $copy.SetAttribute('Id', "CaptureCopy_$id")
        $copy.SetAttribute('DestinationDirectory', 'CaptureFolder')
        if ($file.Name -cne $captureFile.Name) { $copy.SetAttribute('DestinationName', $captureFile.Name) }
        [void]$payloadFile.AppendChild($copy)
        $sharedCount++
    }
}
finally { $sha256.Dispose() }
$offlineSource = Join-Path $stage 'Offline.wxs'
$product.Save($offlineSource)
Write-Host "Bundling $sharedCount identical files once in the offline cabinet."

function Build-Msi([string]$Mode, [string]$Source, [string]$App, [string]$Capture) {
    $output = Join-Path $stage "$Mode-package"
    $slim = if ($Mode -eq 'slim') { 'true' } else { 'false' }
    $intermediate = (Join-Path $stage "$Mode-obj") + '/'
    Invoke-DotNet @('build', $msiProject, '-c', 'Release', '-o', $output, "-p:SlimMsi=$slim",
        "-p:InstallerSource=$Source", "-p:AppPayloadDirectory=$App", "-p:CapturePayloadDirectory=$Capture",
        "-p:IntermediateOutputPath=$intermediate")
}

Build-Msi 'offline' $offlineSource $offlineApp $offlineCapture
Build-Msi 'slim' $productSource $slimApp $slimCapture
$offlineMsi = Join-Path $stage "offline-package\CloudCoreInternetMeter-Offline-$version-x64.msi"
$slimMsi = Join-Path $stage "slim-package\CloudCoreInternetMeter-Slim-$version-x64.msi"
$bundleOutput = Join-Path $stage 'bundle'
$bundleIntermediate = (Join-Path $stage 'bundle-obj') + '/'
Invoke-DotNet @('build', $bundleProject, '-c', 'Release', '-o', $bundleOutput,
    "-p:SlimInstaller=$slimMsi", "-p:IntermediateOutputPath=$bundleIntermediate")
$bundle = Join-Path $bundleOutput "CloudCoreInternetMeter-Setup-$version-x64.exe"
Copy-Item -LiteralPath $offlineMsi, $bundle -Destination $setup -Force
Get-Item -LiteralPath (Join-Path $setup (Split-Path -Leaf $offlineMsi)), (Join-Path $setup (Split-Path -Leaf $bundle))
