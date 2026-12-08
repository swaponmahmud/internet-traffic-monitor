[CmdletBinding()]
param(
    [string]$DotNetExe,
    [string]$InnoCompiler,
    [string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'
$projectDirectory = Split-Path -Parent $PSScriptRoot
$repository = Split-Path -Parent $projectDirectory
$project = Join-Path $projectDirectory 'CloudCoreArchiveManager.csproj'
$sdk = Join-Path $repository '.sdk\dotnet.exe'
$metadata = ([xml](Get-Content -LiteralPath $project -Raw)).Project.PropertyGroup
$runtime = (Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Dependencies.json') -Raw | ConvertFrom-Json).desktopRuntime
$runtimeFile = "windowsdesktop-runtime-$($runtime.version)-win-x64.exe"
$runtimeUrl = "https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/$($runtime.version)/$runtimeFile"

if ($metadata.PublisherName -cne 'CloudCoreSoft' -or
    $metadata.Version -cnotmatch '^\d+\.\d+\.\d+$' -or
    -not $metadata.Product -or $metadata.PackageProjectUrl -cne 'https://cloudcoresoft.com/') {
    throw 'The project must specify the product, publisher, website and three-part version.'
}
if ($runtime.version -cnotmatch '^10\.0\.\d+$' -or $runtime.minimumVersion -cnotmatch '^10\.0\.\d+$' -or
    [version]$runtime.version -lt [version]$runtime.minimumVersion -or
    $runtime.downloadUrl -cne $runtimeUrl -or $runtime.sha256 -cnotmatch '^[0-9a-f]{64}$') {
    throw 'The prerequisite must be the pinned official .NET Desktop 10 x64 installer.'
}

if (-not $DotNetExe) {
    $DotNetExe = if (Test-Path -LiteralPath $sdk -PathType Leaf) { $sdk } else { 'dotnet.exe' }
}
if (-not $InnoCompiler) {
    $candidates = @(
        (Join-Path $projectDirectory 'obj\dependencies\Inno Setup 7\ISCC.exe')
        (Join-Path ${env:ProgramFiles} 'Inno Setup 7\ISCC.exe')
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 7\ISCC.exe')
        (Get-Command 'ISCC.exe' -ErrorAction SilentlyContinue).Source
    )
    $InnoCompiler = $candidates | Where-Object { $_ -and (Test-Path -LiteralPath $_ -PathType Leaf) } | Select-Object -First 1
    if (-not $InnoCompiler) {
        throw 'Install Inno Setup 7 from https://jrsoftware.org/inno-setup/downloads or pass the path to ISCC.exe with -InnoCompiler.'
    }
}
if (-not $OutputDirectory) {
    $OutputDirectory = Join-Path $projectDirectory 'artifacts\setup'
}

$packages = $env:NUGET_PACKAGES
try {
    if (-not $packages -and $DotNetExe -eq $sdk) {
        $env:NUGET_PACKAGES = Join-Path $repository '.sdk\packages'
    }
    $work = (New-Item -ItemType Directory -Path (Join-Path $projectDirectory (
        'obj\setup\' + [guid]::NewGuid().ToString('N')))).FullName
    $publish = Join-Path $work 'publish'
    $publishArguments = @('publish', $project, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'false',
        '-o', $publish, '-p:DebugType=None', '-p:DebugSymbols=false')
    & $DotNetExe @publishArguments
    if ($LASTEXITCODE -ne 0) { throw "Release publish failed (exit $LASTEXITCODE)." }

    $binary = Join-Path $publish 'CloudCoreArchiveManager.exe'
    $config = Join-Path $publish 'CloudCoreArchiveManager.runtimeconfig.json'
    $options = (Get-Content -LiteralPath $config -Raw | ConvertFrom-Json).runtimeOptions
    $frameworks = @('Microsoft.NETCore.App', 'Microsoft.WindowsDesktop.App')
    if ($options.rollForward -cne 'LatestPatch' -or $options.frameworks.Count -ne $frameworks.Count) {
        throw 'The shipped app must use LatestPatch roll-forward with .NET Core and Windows Desktop.'
    }
    foreach ($name in $frameworks) {
        $framework = $options.frameworks | Where-Object name -CEQ $name
        if ($framework.version -cne $runtime.minimumVersion) {
            throw "$name in the shipped app must match the setup minimum ($($runtime.minimumVersion))."
        }
    }

    & (Join-Path $PSScriptRoot 'Get-ArchiveEngine.ps1') -Destination (Join-Path $publish 'Tools\7-Zip') | Out-Null

    $compilerArguments = @(
        '/Qp'
        "/O$work"
        "/DProductName=$($metadata.Product)"
        "/DProductVersion=$($metadata.Version)"
        "/DPublisher=$($metadata.PublisherName)"
        "/DPublisherWebsite=$($metadata.PackageProjectUrl)"
        "/DPublishDir=$publish"
        "/DRuntimeMinimum=$($runtime.minimumVersion)"
        "/DRuntimeFile=$runtimeFile"
        "/DRuntimeUrl=$runtimeUrl"
        "/DRuntimeSha256=$($runtime.sha256)"
        (Join-Path $PSScriptRoot 'Setup.iss')
    )
    & $InnoCompiler @compilerArguments
    if ($LASTEXITCODE -ne 0) { throw "Inno Setup compilation failed (exit $LASTEXITCODE)." }

    $setup = Join-Path $work 'Setup.exe'
    & (Join-Path $PSScriptRoot 'Verify-Publisher.ps1') -AppPath $binary -SetupPath $setup
    $output = (New-Item -ItemType Directory -Path $OutputDirectory -Force).FullName
    $final = Join-Path $output 'Setup.exe'
    Copy-Item -LiteralPath $setup -Destination $final -Force
    Write-Output "Release app: $binary"
    Get-FileHash -LiteralPath $final -Algorithm SHA256
} finally {
    $env:NUGET_PACKAGES = $packages
}
