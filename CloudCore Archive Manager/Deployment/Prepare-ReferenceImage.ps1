<#
.SYNOPSIS
Installs CloudCore Archive Manager for all users and prepares defaults for first sign-in.

.DESCRIPTION
Run without arguments to preview. Run with -Apply in an elevated Windows Audit Mode
session on the booted reference image. Setup.exe is expected beside this script.
The script uses Windows DISM to apply defaults for new profiles.

Use -BaseAssociations and -Extensions without -Apply to generate XML for review
without running Setup or DISM. The baseline should be the full export from the
same Windows release and edition as the reference image.
#>
[CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High', DefaultParameterSetName = 'Preview')]
param(
    [Parameter(Mandatory, ParameterSetName = 'Apply')]
    [switch]$Apply,

    [Parameter(ParameterSetName = 'Preview')]
    [Parameter(ParameterSetName = 'Apply')]
    [string]$SetupPath,

    [Parameter(Mandatory, ParameterSetName = 'XmlOnly')]
    [Parameter(ParameterSetName = 'Apply')]
    [string]$BaseAssociations,

    [Parameter(Mandatory, ParameterSetName = 'XmlOnly')]
    [ValidatePattern('^\.[a-z0-9]{1,12}$')]
    [string[]]$Extensions,

    [Parameter(ParameterSetName = 'XmlOnly')]
    [Parameter(ParameterSetName = 'Apply')]
    [string]$OutputDirectory
)

Set-StrictMode -Version 3
$ErrorActionPreference = 'Stop'
$product = 'CloudCore Archive Manager'
$publisher = 'CloudCoreSoft'
$progIdPrefix = 'CloudCoreSoft.CloudCoreArchiveManager'
$capabilitiesPath = 'SOFTWARE\CloudCoreSoft\CloudCoreArchiveManager\Capabilities'
$appExe = 'CloudCoreArchiveManager.exe'

function Get-RegistryValue {
    param([Microsoft.Win32.RegistryKey]$Hive, [string]$Path, [string]$Name)
    $key = $Hive.OpenSubKey($Path)
    if ($null -ne $key) {
        try { $key.GetValue($Name) }
        finally { $key.Dispose() }
    }
}

function Assert-ReferenceComputer {
    param([Microsoft.Win32.RegistryKey]$Hive)
    $windowsKey = 'SOFTWARE\Microsoft\Windows NT\CurrentVersion'
    $build = Get-RegistryValue $Hive $windowsKey 'CurrentBuild'
    $installationType = Get-RegistryValue $Hive $windowsKey 'InstallationType'
    if ([int]$build -lt 10240 -or $installationType -ne 'Client') {
        throw 'Use a Windows 10 or Windows 11 reference image.'
    }

    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    try {
        $principal = [Security.Principal.WindowsPrincipal]::new($identity)
        if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
            throw 'Open 64-bit Windows PowerShell as administrator on the reference image.'
        }

        $imageState = Get-RegistryValue $Hive 'SOFTWARE\Microsoft\Windows\CurrentVersion\Setup\State' 'ImageState'
        $auditBoot = Get-RegistryValue $Hive 'SYSTEM\Setup\Status' 'AuditBoot'
        $auditInProgress = Get-RegistryValue $Hive 'SYSTEM\Setup' 'AuditInProgress'
        $auditState = $imageState -in @('IMAGE_STATE_SPECIALIZE_RESEAL_TO_AUDIT', 'IMAGE_STATE_GENERALIZE_RESEAL_TO_AUDIT')
        $builtInAdministrator = $identity.User.Value -match '^S-1-5-21-(\d+-){3}500$'
        if ($imageState -eq 'IMAGE_STATE_COMPLETE' -or
            -not ($auditBoot -eq 1 -or $auditInProgress -eq 1 -or ($auditState -and $builtInAdministrator))) {
            throw 'Windows Audit Mode was not detected. Boot the reference image into Audit Mode before using -Apply.'
        }
    }
    finally { $identity.Dispose() }
}

function Get-CloudCoreMachineAssociations {
    param([Microsoft.Win32.RegistryKey]$Hive, [version]$SetupVersion)
    if ((Get-RegistryValue $Hive 'SOFTWARE\RegisteredApplications' $product) -ne $capabilitiesPath) {
        throw 'CloudCore is not registered for all users. Check the Setup log before retrying.'
    }

    $exe = Get-RegistryValue $Hive "SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\$appExe" ''
    $programFiles = Get-RegistryValue $Hive 'SOFTWARE\Microsoft\Windows\CurrentVersion' 'ProgramFilesDir'
    $appDirectory = Join-Path $programFiles "$publisher\$product"
    $expectedExe = Join-Path $appDirectory $appExe
    $appDll = Join-Path $appDirectory 'CloudCoreArchiveManager.dll'
    if ($exe -ne $expectedExe -or -not [IO.File]::Exists($exe) -or -not [IO.File]::Exists($appDll)) {
        throw 'The registered executable and application DLL must both be present in the all-users installation directory.'
    }

    $versionInfo = [Diagnostics.FileVersionInfo]::GetVersionInfo($exe)
    $appVersion = [Reflection.AssemblyName]::GetAssemblyName($appDll).Version
    if (([string]$versionInfo.CompanyName).Trim() -cne $publisher -or $appVersion.ToString(3) -ne $SetupVersion.ToString(3)) {
        throw 'The installed application publisher or version does not match this Setup.'
    }

    $key = $Hive.OpenSubKey("$capabilitiesPath\FileAssociations")
    if ($null -eq $key) { throw 'Setup did not register machine-wide file associations.' }
    $map = [ordered]@{}
    try {
        foreach ($extension in ($key.GetValueNames() | Sort-Object)) {
            $progId = $key.GetValue($extension)
            $command = Get-RegistryValue $Hive "SOFTWARE\Classes\$progId\shell\open\command" ''
            $expectedCommand = '"{0}" "%1"' -f $exe
            if ($extension -cnotmatch '^\.[a-z0-9]{1,12}$' -or
                $progId -cne "$progIdPrefix$extension" -or $command -ne $expectedCommand) {
                throw "Invalid CloudCore machine association for $extension."
            }
            $map[$extension] = $progId
        }
    }
    finally { $key.Dispose() }

    foreach ($required in @('.7z', '.iso', '.rar', '.zip')) {
        if (-not $map.Contains($required)) { throw "Setup did not register $required for all users." }
    }
    $map
}

function Get-NewOutputPath {
    param([string]$RequestedPath)
    if ($RequestedPath) {
        return $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($RequestedPath)
    }
    Join-Path ([IO.Path]::GetTempPath()) "CloudCore-ImageDeployment-$([Guid]::NewGuid().ToString('N'))"
}

function Read-AssociationBaseline {
    param([string]$BaselinePath, [switch]$AllowEmpty)
    $settings = [Xml.XmlReaderSettings]::new()
    $settings.DtdProcessing = [Xml.DtdProcessing]::Prohibit
    $settings.XmlResolver = $null
    $settings.MaxCharactersInDocument = 4MB
    $reader = [Xml.XmlReader]::Create($BaselinePath, $settings)
    $document = [Xml.XmlDocument]::new()
    $document.XmlResolver = $null
    try { $document.Load($reader) }
    finally { $reader.Dispose() }

    $root = $document.DocumentElement
    if ($null -eq $root -or $root.Name -cne 'DefaultAssociations' -or
        $root.NamespaceURI -ne '' -or
        (-not $AllowEmpty -and $root.SelectNodes('Association[@Identifier and @ProgId]').Count -eq 0)) {
        throw 'The baseline must be a non-empty DISM DefaultAssociations XML export.'
    }
    return ,$document
}

function Add-MissingBaselineAssociations {
    param([Xml.XmlDocument]$ExportedBaseline, [Xml.XmlDocument]$ImageBaseline)
    $root = $ExportedBaseline.DocumentElement
    $identifiers = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($association in $root.SelectNodes('Association[@Identifier]')) {
        [void]$identifiers.Add($association.GetAttribute('Identifier'))
    }
    foreach ($association in $ImageBaseline.DocumentElement.SelectNodes('Association[@Identifier and @ProgId]')) {
        if ($identifiers.Add($association.GetAttribute('Identifier'))) {
            [void]$root.AppendChild($ExportedBaseline.ImportNode($association, $true))
        }
    }
}

function Merge-Associations {
    param(
        [Xml.XmlDocument]$Document,
        [System.Collections.IDictionary]$Map,
        [string]$Destination
    )
    $root = $Document.DocumentElement
    $updated = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($association in $root.SelectNodes('Association')) {
        $identifier = $association.GetAttribute('Identifier').ToLowerInvariant()
        if ($Map.Contains($identifier)) {
            if (-not $updated.Add($identifier)) { throw "The baseline contains duplicate entries for $identifier." }
            $association.SetAttribute('ProgId', $Map[$identifier])
            $association.SetAttribute('ApplicationName', $product)
        }
    }
    foreach ($extension in $Map.Keys) {
        if ($updated.Contains($extension)) { continue }
        $association = $Document.CreateElement('Association')
        $association.SetAttribute('Identifier', $extension)
        $association.SetAttribute('ProgId', $Map[$extension])
        $association.SetAttribute('ApplicationName', $product)
        [void]$root.AppendChild($association)
    }

    $settings = [Xml.XmlWriterSettings]::new()
    $settings.Indent = $true
    $settings.Encoding = [Text.UTF8Encoding]::new($false)
    $stream = [IO.File]::Open($Destination, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write)
    try {
        $writer = [Xml.XmlWriter]::Create($stream, $settings)
        try { $Document.Save($writer) }
        finally { $writer.Dispose() }
    }
    finally { $stream.Dispose() }
}

function Invoke-Dism {
    param([string]$Arguments, [string]$LogPath)
    $dism = Join-Path ([Environment]::SystemDirectory) 'Dism.exe'
    $commandLine = '/English /Online {0} /LogPath:"{1}"' -f $Arguments, $LogPath
    $process = Start-Process -FilePath $dism -ArgumentList $commandLine -NoNewWindow -PassThru -Wait
    try {
        if ($process.ExitCode -ne 0) {
            throw "DISM failed with exit code $($process.ExitCode). See $LogPath."
        }
    }
    finally { $process.Dispose() }
}

if ($PSCmdlet.ParameterSetName -eq 'Preview' -or ($PSCmdlet.ParameterSetName -eq 'Apply' -and -not $Apply)) {
    Write-Output 'Preview. The reference image can receive an all-users Setup installation and CloudCore defaults at first sign-in.'
    Write-Output 'Run with -Apply in an elevated 64-bit Windows PowerShell session in Audit Mode. Use -Apply -WhatIf to review the target computer.'
    return
}

$output = Get-NewOutputPath $OutputDirectory
$mergedPath = Join-Path $output 'CloudCore-DefaultAssociations.xml'
if ($PSCmdlet.ParameterSetName -eq 'XmlOnly') {
    $baseline = Read-AssociationBaseline (Get-Item -LiteralPath $BaseAssociations).FullName
    $map = [ordered]@{}
    foreach ($extension in ($Extensions | ForEach-Object { $_.ToLowerInvariant() } | Sort-Object -Unique)) {
        $map[$extension] = "$progIdPrefix$extension"
    }
    if ($PSCmdlet.ShouldProcess($mergedPath, 'Create association XML for review')) {
        [void][IO.Directory]::CreateDirectory($output)
        Merge-Associations $baseline $map $mergedPath
        Write-Output "Association XML for review was saved to $mergedPath."
    }
    return
}

if (-not $PSCmdlet.ShouldProcess($env:COMPUTERNAME, 'Install CloudCore for all users and set archive defaults for new profiles')) { return }

if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT -or -not [Environment]::Is64BitProcess -or
    [Runtime.InteropServices.RuntimeInformation]::OSArchitecture -ne [Runtime.InteropServices.Architecture]::X64) {
    throw 'Run in 64-bit Windows PowerShell on an x64 Windows reference image.'
}

$machine = [Microsoft.Win32.RegistryKey]::OpenBaseKey('LocalMachine', 'Registry64')
try {
    Assert-ReferenceComputer $machine
    if (-not $SetupPath) { $SetupPath = Join-Path $PSScriptRoot 'Setup.exe' }
    $setup = Get-Item -LiteralPath $SetupPath
    if ($setup.PSIsContainer -or $setup.Name -ine 'Setup.exe' -or $setup.FullName.StartsWith('\\')) {
        throw 'Copy CloudCore Archive Manager Setup.exe to a local path on the reference PC and use -SetupPath if needed.'
    }
    $metadata = $setup.VersionInfo
    $setupVersion = $null
    if (([string]$metadata.CompanyName).Trim() -cne $publisher -or ([string]$metadata.ProductName).Trim() -cne $product -or
        -not [version]::TryParse(([string]$metadata.ProductVersion).Trim(), [ref]$setupVersion) -or
        $setupVersion -lt [version]'1.2.0') {
        throw 'Use the CloudCore Archive Manager Setup.exe supplied with this deployment kit. Version 1.2.0 or later is required.'
    }

    $baselinePath = Join-Path $output 'Original-DefaultAssociations.xml'
    $imageBaselinePath = Join-Path $output 'Original-ImageDefaultAssociations.xml'
    $systemDefaults = Join-Path ([Environment]::SystemDirectory) 'OEMDefaultAssociations.xml'
    $setupLog = Join-Path $output 'Setup.log'
    $dismLog = Join-Path $output 'DISM.log'
    foreach ($path in @($baselinePath, $imageBaselinePath, $mergedPath, $setupLog, $dismLog)) {
        if ([IO.File]::Exists($path)) { throw "The output file $path already exists. Use a new output directory." }
    }
    [void][IO.Directory]::CreateDirectory($output)
    if ($BaseAssociations) {
        [IO.File]::Copy((Get-Item -LiteralPath $BaseAssociations).FullName, $baselinePath)
        $baseline = Read-AssociationBaseline $baselinePath
    }
    else {
        Invoke-Dism ('/Export-DefaultAppAssociations:"{0}"' -f $baselinePath) $dismLog
        if ([IO.File]::Exists($systemDefaults)) {
            # A user export can omit implied handlers that are already in the image.
            [IO.File]::Copy($systemDefaults, $imageBaselinePath)
            $baseline = Read-AssociationBaseline $baselinePath -AllowEmpty
            Add-MissingBaselineAssociations $baseline (Read-AssociationBaseline $imageBaselinePath)
        }
        else {
            $baseline = Read-AssociationBaseline $baselinePath
        }
    }

    $setupArguments = '/ALLUSERS /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NOTASKS /RESTARTEXITCODE=3010 /LOG:"{0}"' -f $setupLog
    $process = Start-Process -FilePath $setup.FullName -ArgumentList $setupArguments -PassThru -Wait
    try {
        if ($process.ExitCode -in @(8, 3010)) {
            throw "Setup needs a restart. Reboot into Audit Mode and retry with a new output directory. See $setupLog."
        }
        if ($process.ExitCode -ne 0) {
            throw "Setup failed with exit code $($process.ExitCode). See $setupLog."
        }
    }
    finally { $process.Dispose() }

    $map = Get-CloudCoreMachineAssociations $machine $setupVersion
    Merge-Associations $baseline $map $mergedPath
    Invoke-Dism ('/Import-DefaultAppAssociations:"{0}"' -f $mergedPath) $dismLog
    Invoke-Dism '/Get-DefaultAppAssociations' $dismLog
    Write-Output "Provisioned $product $($setupVersion.ToString(3)) as the initial handler for $($map.Count) formats."
    Write-Output "Deployment output was saved to $output."
}
finally { $machine.Dispose() }
