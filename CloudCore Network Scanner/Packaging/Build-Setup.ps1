[CmdletBinding()]
param(
    [string]$DotNetExe,
    [string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'
$projectDirectory = Split-Path -Parent $PSScriptRoot
$repositoryDirectory = Split-Path -Parent $projectDirectory
$project = Join-Path $projectDirectory 'CloudCoreNetworkScanner.csproj'
$bundledSdk = Join-Path $repositoryDirectory '.sdk\dotnet.exe'
$previousPackages = $env:NUGET_PACKAGES

if (-not $DotNetExe) {
    if (Test-Path -LiteralPath $bundledSdk -PathType Leaf) {
        $DotNetExe = $bundledSdk
    } else {
        $DotNetExe = (Get-Command dotnet -CommandType Application).Source
    }
}
if (-not $OutputDirectory) {
    $OutputDirectory = Join-Path $projectDirectory 'artifacts\setup'
}

function Invoke-DotNet {
    param([string[]]$Arguments)

    & $DotNetExe @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet $($Arguments[0]) failed with exit code $LASTEXITCODE."
    }
}

$metadata = [xml](Get-Content -LiteralPath (Join-Path $projectDirectory 'Directory.Build.props') -Raw)
$minimum = [string]$metadata.Project.PropertyGroup.MinimumDesktopRuntime
$setupName = [string]$metadata.Project.PropertyGroup.InstallerFileName
$productName = [string]$metadata.Project.PropertyGroup.Product
$productVersion = [string]$metadata.Project.PropertyGroup.Version
$runtime = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Prerequisites.lock.json') -Raw | ConvertFrom-Json
$runtimeFile = "windowsdesktop-runtime-$($runtime.version)-win-x64.exe"
$runtimeUrl = "https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/$($runtime.version)/$runtimeFile"
if ($minimum -cnotmatch '^10\.0\.\d+$' -or $runtime.version -cnotmatch '^10\.0\.\d+$' -or
    [version]$runtime.version -lt [version]$minimum -or $runtime.fileName -cne $runtimeFile -or
    $runtime.downloadUrl -cne $runtimeUrl -or [long]$runtime.size -le 0 -or
    $runtime.sha512 -cnotmatch '^[0-9a-f]{128}$') {
    throw 'The pinned runtime must match the published Microsoft .NET Desktop Runtime 10 x64 payload and meet the app minimum.'
}

try {
    if ($DotNetExe -eq $bundledSdk -and -not $previousPackages) {
        $env:NUGET_PACKAGES = Join-Path $repositoryDirectory '.sdk\packages'
    }

    $staging = Join-Path $projectDirectory ('obj\setup\' + [Guid]::NewGuid().ToString('N'))
    $publish = Join-Path $staging 'publish'
    $msiOutput = Join-Path $staging 'msi'
    $bundleOutput = Join-Path $staging 'bundle'

    Invoke-DotNet @(
        'publish', $project, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'false',
        '-p:DebugType=None', '-p:DebugSymbols=false', '-o', $publish
    )

    $configPath = Join-Path $publish 'CloudCoreNetworkScanner.runtimeconfig.json'
    $runtimeOptions = (Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json).runtimeOptions
    $requiredFrameworks = @('Microsoft.NETCore.App', 'Microsoft.WindowsDesktop.App')
    if ($runtimeOptions.rollForward -cne 'LatestPatch' -or $runtimeOptions.frameworks.Count -ne $requiredFrameworks.Count) {
        throw 'The published app must use LatestPatch roll-forward with .NET Core and Windows Desktop frameworks.'
    }
    foreach ($frameworkName in $requiredFrameworks) {
        $framework = $runtimeOptions.frameworks | Where-Object name -CEQ $frameworkName
        if ($framework.version -cne $minimum) {
            throw "$frameworkName in the published app must use the same minimum version as setup ($minimum)."
        }
    }

    $installerProject = Join-Path $PSScriptRoot 'CloudCoreNetworkScanner.Installer.wixproj'
    Invoke-DotNet @(
        'build', $installerProject, '-c', 'Release', '-o', $msiOutput,
        "-p:BaseIntermediateOutputPath=$(Join-Path $staging 'msi-obj')/", "-p:AppPayloadDirectory=$publish"
    )
    $msiPath = Join-Path $msiOutput 'CloudCoreNetworkScanner.msi'

    $bundleProject = Join-Path $PSScriptRoot 'Online\CloudCoreNetworkScanner.Setup.wixproj'
    Invoke-DotNet @(
        'build', $bundleProject, '-c', 'Release', '-o', $bundleOutput,
        "-p:BaseIntermediateOutputPath=$(Join-Path $staging 'bundle-obj')/", "-p:AppInstaller=$msiPath",
        "-p:RuntimeFileName=$($runtime.fileName)", "-p:RuntimeDownloadUrl=$($runtime.downloadUrl)",
        "-p:RuntimePayloadSize=$($runtime.size)", "-p:RuntimePayloadHash=$($runtime.sha512)"
    )

    $setupPath = Join-Path $bundleOutput $setupName
    & (Join-Path $PSScriptRoot 'Verify-Packaging.ps1') -SetupPath $setupPath -MsiPath $msiPath `
        -AppPath (Join-Path $publish 'CloudCoreNetworkScanner.exe') -ProductName $productName -ProductVersion $productVersion

    $output = (New-Item -ItemType Directory -Path $OutputDirectory -Force).FullName
    $finalSetup = Join-Path $output $setupName
    Copy-Item -LiteralPath $setupPath -Destination $finalSetup -Force
    Get-Item -LiteralPath $finalSetup
} finally {
    $env:NUGET_PACKAGES = $previousPackages
}
