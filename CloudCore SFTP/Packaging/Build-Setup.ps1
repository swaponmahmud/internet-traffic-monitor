[CmdletBinding()]
param(
    [string]$DotNetExe,
    [string]$PackageSource,
    [string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'
$projectDirectory = Split-Path -Parent $PSScriptRoot
$project = Join-Path $projectDirectory 'CloudCoreSftp.csproj'
$bundledSdk = Join-Path (Split-Path -Parent $projectDirectory) '.sdk/dotnet.exe'
if (-not $DotNetExe) {
    $DotNetExe = if (Test-Path -LiteralPath $bundledSdk) { $bundledSdk } else { 'dotnet' }
}

function Invoke-DotNet([string[]]$Arguments) {
    & $DotNetExe @Arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($Arguments[0]) failed with exit code $LASTEXITCODE." }
}

$restore = @()
if ($PackageSource) {
    $restore += "-p:RestoreSources=$((Resolve-Path -LiteralPath $PackageSource).Path)"
}

$metadata = (Invoke-DotNet @('msbuild', $project, '-nologo', '-getProperty:Product,Publisher,Version') |
    Out-String | ConvertFrom-Json).Properties
if ($metadata.Publisher -cne 'CloudCoreSoft' -or $metadata.Version -notmatch '^\d+\.\d+\.\d+$') {
    throw 'Set the required Publisher and a three-part Version in CloudCoreSftp.csproj.'
}

$runtime = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Prerequisites.lock.json') -Raw | ConvertFrom-Json
if ($runtime.version -notmatch '^10\.0\.\d+$' -or [long]$runtime.size -le 0 -or
    $runtime.sha512 -notmatch '^[a-f0-9]{128}$') {
    throw 'Update the prerequisite manifest using the Microsoft .NET 10 release metadata.'
}

$stage = Join-Path $projectDirectory ('artifacts/stage/' + [Guid]::NewGuid().ToString('N'))
$publish = Join-Path $stage 'app'
$msi = Join-Path $stage 'msi'
$bundle = Join-Path $stage 'bundle'
Invoke-DotNet (@('publish', $project, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'false',
    '-p:RestoreLockedMode=true', '-p:DebugType=None', '-p:DebugSymbols=false', '-o', $publish) + $restore)

$configuration = (Get-Content -LiteralPath (Join-Path $publish 'CloudCoreSftp.runtimeconfig.json') -Raw |
    ConvertFrom-Json).runtimeOptions
$desktopMinimum = ($configuration.frameworks | Where-Object name -ceq 'Microsoft.WindowsDesktop.App').version
$coreMinimum = ($configuration.frameworks | Where-Object name -ceq 'Microsoft.NETCore.App').version
if ($configuration.rollForward -cne 'LatestPatch') { throw 'Use LatestPatch for app runtime roll-forward.' }
foreach ($minimum in @($desktopMinimum, $coreMinimum)) {
    if ($minimum -notmatch '^10\.0\.\d+$' -or [version]$minimum -gt [version]$runtime.version) {
        throw 'The runtime payload must satisfy both app framework requirements.'
    }
}

$common = @("-p:ProductName=$($metadata.Product)", "-p:PublisherName=$($metadata.Publisher)",
    "-p:ReleaseVersion=$($metadata.Version)", "-p:DesktopMinimum=$desktopMinimum", "-p:CoreMinimum=$coreMinimum")
Invoke-DotNet (@('build', (Join-Path $PSScriptRoot 'Installer.wixproj'), '-c', 'Release', '-o', $msi,
    "-p:BaseIntermediateOutputPath=$(Join-Path $stage 'msi-obj')/", "-p:AppPayload=$publish") + $common + $restore)

$runtimeFile = "windowsdesktop-runtime-$($runtime.version)-win-x64.exe"
$runtimeUrl = "https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/$($runtime.version)/$runtimeFile"
$msiFile = Join-Path $msi 'CloudCoreSftp.msi'
Invoke-DotNet (@('build', (Join-Path $PSScriptRoot 'Online/Setup.wixproj'), '-c', 'Release', '-o', $bundle,
    "-p:BaseIntermediateOutputPath=$(Join-Path $stage 'bundle-obj')/", "-p:AppInstaller=$msiFile",
    "-p:RuntimeFileName=$runtimeFile", "-p:RuntimeUrl=$runtimeUrl", "-p:RuntimeSize=$($runtime.size)",
    "-p:RuntimeHash=$($runtime.sha512)") + $common + $restore)

if (-not $OutputDirectory) { $OutputDirectory = Join-Path $projectDirectory 'artifacts/release' }
$output = (New-Item -ItemType Directory -Force -Path $OutputDirectory).FullName
# WiX reserves Setup.exe as a direct output name. Validate the renamed release artifact.
Copy-Item -LiteralPath (Join-Path $bundle 'CloudCoreSftpSetup.exe') -Destination (Join-Path $output 'Setup.exe')
& (Join-Path $PSScriptRoot 'Verify-Packaging.ps1') -AppExe (Join-Path $publish 'CloudCoreSftp.exe') `
    -SetupExe (Join-Path $output 'Setup.exe') -MsiFile $msiFile
Get-Item -LiteralPath (Join-Path $output 'Setup.exe')
