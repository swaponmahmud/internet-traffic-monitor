[CmdletBinding()]
param(
    [string]$DotNetExe,
    [string]$EngineDirectory,
    [string]$OutputDirectory,
    [string]$RingtoneWav
)

$ErrorActionPreference = 'Stop'
$projectDirectory = Split-Path -Parent $PSScriptRoot
$repositoryDirectory = Split-Path -Parent $projectDirectory
$project = Join-Path $projectDirectory 'CloudCoreSipClient.csproj'
$bundledSdk = Join-Path $repositoryDirectory '.sdk\dotnet.exe'
$previousPackages = $env:NUGET_PACKAGES
$ringtone = $null

if ($RingtoneWav) {
    if (-not (Test-Path -LiteralPath $RingtoneWav -PathType Leaf)) {
        throw "The ringtone WAV file does not exist: $RingtoneWav"
    }
    $ringtone = Get-Item -LiteralPath $RingtoneWav
    if ($ringtone.Extension -ne '.wav') {
        throw 'Use a WAV file for the incoming ringtone.'
    }
}

if (-not $DotNetExe) {
    if (Test-Path -LiteralPath $bundledSdk -PathType Leaf) {
        $DotNetExe = $bundledSdk
    }
    else {
        $DotNetExe = (Get-Command dotnet -CommandType Application).Source
    }
}
function Invoke-DotNet {
    param([string[]]$Arguments)

    & $DotNetExe @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet $($Arguments[0]) failed with exit code $LASTEXITCODE."
    }
}

$runtime = (Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Prerequisites.lock.json') -Raw | ConvertFrom-Json).desktopRuntime
$expectedRuntimeFile = "windowsdesktop-runtime-$($runtime.version)-win-x64.exe"
$expectedRuntimeUrl = "https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/$($runtime.version)/$expectedRuntimeFile"
if ($runtime.version -notmatch '^10\.0\.\d+$' -or $runtime.fileName -cne $expectedRuntimeFile -or
    $runtime.downloadUrl -cne $expectedRuntimeUrl -or [long]$runtime.size -le 0 -or
    $runtime.sha512 -notmatch '^[0-9a-f]{128}$') {
    throw 'The pinned Microsoft .NET Desktop Runtime payload is invalid. Update Prerequisites.lock.json from the Microsoft release metadata.'
}

try {
    if ($DotNetExe -eq $bundledSdk -and -not $previousPackages) {
        $env:NUGET_PACKAGES = Join-Path $repositoryDirectory '.sdk\packages'
    }

    $propertyOutput = Invoke-DotNet @(
        'msbuild', $project, '-nologo', '-p:Configuration=Release', '-p:RuntimeIdentifier=win-x64',
        '-getProperty:Product,PublisherName,Version,ApplicationIcon'
    )
    $propertyOutput = $propertyOutput -join "`n"
    $jsonStart = $propertyOutput.IndexOf("{`n", [StringComparison]::Ordinal)
    if ($jsonStart -lt 0) {
        throw 'MSBuild did not return the application product, publisher, and version metadata.'
    }
    $projectProperties = ($propertyOutput.Substring($jsonStart) | ConvertFrom-Json).Properties
    if ($projectProperties.PublisherName -cne 'CloudCoreSoft' -or -not $projectProperties.Product -or
        $projectProperties.Version -notmatch '^\d+\.\d+\.\d+$') {
        throw 'Set Product, PublisherName (CloudCoreSoft), and a three-part Version in CloudCoreSipClient.csproj.'
    }
    if (-not $OutputDirectory) {
        $OutputDirectory = Join-Path $projectDirectory 'artifacts\setup'
        if ($ringtone) {
            $OutputDirectory = Join-Path $OutputDirectory "$($projectProperties.Version)-ringtone"
        }
    }
    $applicationIcon = Join-Path $projectDirectory $projectProperties.ApplicationIcon
    if (-not (Test-Path -LiteralPath $applicationIcon -PathType Leaf)) {
        throw "The application icon is missing: $applicationIcon"
    }

    if (-not $EngineDirectory) {
        $EngineDirectory = Join-Path $projectDirectory 'Native\payload\win-x64'
        & (Join-Path $projectDirectory 'Native\Get-Baresip.ps1')
    }
    $EngineDirectory = (Resolve-Path -LiteralPath $EngineDirectory).Path
    if (-not (Test-Path -LiteralPath (Join-Path $EngineDirectory 'baresip.exe') -PathType Leaf)) {
        throw "The Baresip payload is missing baresip.exe in $EngineDirectory."
    }

    $stage = Join-Path $repositoryDirectory ('artifacts\cloudcore-sip-client\installer-build\' + [Guid]::NewGuid().ToString('N'))
    $publish = Join-Path $stage 'publish'
    $msiOutput = Join-Path $stage 'msi'
    $setupOutput = Join-Path $stage 'setup'
    New-Item -ItemType Directory -Force -Path $publish, $msiOutput, $setupOutput | Out-Null

    Invoke-DotNet @(
        'publish', $project, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'false',
        '-p:PublishSingleFile=false', '-p:DebugType=None', '-p:DebugSymbols=false',
        "-p:BaresipPayloadDirectory=$EngineDirectory", '-o', $publish
    )
    if (-not (Test-Path -LiteralPath (Join-Path $publish 'Engine\baresip.exe') -PathType Leaf)) {
        throw 'The framework-dependent publish did not include Engine\baresip.exe.'
    }
    if ($ringtone) {
        Copy-Item -LiteralPath $ringtone.FullName -Destination (Join-Path $publish 'Engine\sounds\ring.wav') -Force
    }

    $runtimeConfig = Get-Content -LiteralPath (Join-Path $publish 'CloudCoreSipClient.runtimeconfig.json') -Raw | ConvertFrom-Json
    $runtimeOptions = $runtimeConfig.runtimeOptions
    if ($runtimeOptions.rollForward -cne 'LatestPatch') {
        throw 'Set RollForward to LatestPatch in CloudCoreSipClient.csproj to match Setup runtime detection.'
    }
    $desktopMinimum = $runtimeOptions.frameworks | Where-Object name -CEQ 'Microsoft.WindowsDesktop.App' | Select-Object -ExpandProperty version
    $coreMinimum = $runtimeOptions.frameworks | Where-Object name -CEQ 'Microsoft.NETCore.App' | Select-Object -ExpandProperty version
    foreach ($frameworkMinimum in @($desktopMinimum, $coreMinimum)) {
        if ($frameworkMinimum -notmatch '^10\.0\.\d+$' -or [version]$frameworkMinimum -gt [version]$runtime.version) {
            throw 'The pinned runtime must satisfy both .NET 10 framework versions in the published runtime configuration.'
        }
    }

    $commonProperties = @(
        "-p:ProductName=$($projectProperties.Product)",
        "-p:PublisherName=$($projectProperties.PublisherName)",
        "-p:ReleaseVersion=$($projectProperties.Version)",
        "-p:ApplicationIcon=$applicationIcon",
        "-p:DesktopRuntimeMinimum=$desktopMinimum",
        "-p:CoreRuntimeMinimum=$coreMinimum"
    )
    $installerProject = Join-Path $PSScriptRoot 'CloudCoreSipClient.Installer.wixproj'
    Invoke-DotNet (@(
        'build', $installerProject, '-c', 'Release', '-o', $msiOutput,
        "-p:BaseIntermediateOutputPath=$(Join-Path $stage 'msi-obj')/", "-p:AppPayloadDirectory=$publish"
    ) + $commonProperties)

    $msiName = "CloudCoreSipClient-$($projectProperties.Version)-x64.msi"
    $msiPath = Join-Path $msiOutput $msiName
    $setupProject = Join-Path $PSScriptRoot 'Online\CloudCoreSipClient.Setup.wixproj'
    Invoke-DotNet (@(
        'build', $setupProject, '-c', 'Release', '-o', $setupOutput,
        "-p:BaseIntermediateOutputPath=$(Join-Path $stage 'setup-obj')/", "-p:AppInstaller=$msiPath",
        "-p:RuntimeFileName=$($runtime.fileName)", "-p:RuntimeDownloadUrl=$($runtime.downloadUrl)",
        "-p:RuntimePayloadSize=$($runtime.size)", "-p:RuntimePayloadHash=$($runtime.sha512)"
    ) + $commonProperties)

    $output = (New-Item -ItemType Directory -Force -Path $OutputDirectory).FullName
    $setupName = 'CloudCoreSipClientSetup.exe'
    Copy-Item -LiteralPath $msiPath, (Join-Path $setupOutput $setupName) -Destination $output -Force
    Get-Item -LiteralPath (Join-Path $output $setupName), (Join-Path $output $msiName)
}
finally {
    $env:NUGET_PACKAGES = $previousPackages
}
