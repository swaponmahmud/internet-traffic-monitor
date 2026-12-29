[CmdletBinding()]
param(
  [Parameter(Mandatory)][string] $MsiPath,
  [Parameter(Mandatory)][string] $OutputPath,
  [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string] $Version,
  [string] $Rustc = 'rustc',
  [string] $ResourceCompiler = 'rc'
)

$ErrorActionPreference = 'Stop'
$msi = Get-Item -LiteralPath $MsiPath
if ($msi.PSIsContainer -or $msi.Extension -ne '.msi') { throw 'Supply the GridCraft Windows MSI.' }
$output = [IO.Path]::GetFullPath($OutputPath)
if (Test-Path -LiteralPath $output) { throw "Setup output already exists: $output" }
$publisher = (Get-Content -LiteralPath (Join-Path $PSScriptRoot 'publisher.txt') -Raw).Trim()
$installer = New-Object -ComObject WindowsInstaller.Installer
$database = $installer.OpenDatabase($msi.FullName, 0)
$view = $database.OpenView('SELECT `Property`, `Value` FROM `Property`')
$view.Execute()
$properties = @{}
while ($row = $view.Fetch()) {
  $key = $row.GetType().InvokeMember('StringData', 'GetProperty', $null, $row, @(1))
  $properties[$key] = $row.GetType().InvokeMember('StringData', 'GetProperty', $null, $row, @(2))
}
$view.Close()
if ($properties.ProductName -cne 'GridCraft' -or $properties.ProductVersion -cne $Version -or $properties.Manufacturer -cne $publisher) {
  throw 'The MSI product, version or publisher does not match this Setup.'
}

$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
$icon = ([IO.Path]::Combine($root, 'assets\app-icon\gridcraft.ico')).Replace('\', '\\')
$work = New-Item -ItemType Directory -Path (Join-Path (Split-Path -Parent $output) ('.setup-' + [Guid]::NewGuid().ToString('N')))
$rcFile = Join-Path $work.FullName 'setup.rc'
$resFile = Join-Path $work.FullName 'setup.res'
$manifest = Join-Path $work.FullName 'setup.manifest'
$binary = Join-Path $work.FullName 'GridCraftSetup.exe'

@'
<?xml version="1.0" encoding="utf-8"?>
<assembly xmlns="urn:schemas-microsoft-com:asm.v1" manifestVersion="1.0">
  <trustInfo xmlns="urn:schemas-microsoft-com:asm.v3">
    <security><requestedPrivileges>
      <requestedExecutionLevel level="asInvoker" uiAccess="false" />
    </requestedPrivileges></security>
  </trustInfo>
</assembly>
'@ | Set-Content -LiteralPath $manifest -Encoding Ascii

$numericVersion = $Version.Replace('.', ',') + ',0'
$escapedManifest = $manifest.Replace('\', '\\')
@"
1 ICON "$icon"
1 24 "$escapedManifest"
1 VERSIONINFO
 FILEVERSION $numericVersion
 PRODUCTVERSION $numericVersion
 FILEOS 0x40004
 FILETYPE 1
BEGIN
  BLOCK "StringFileInfo"
  BEGIN
    BLOCK "040904b0"
    BEGIN
      VALUE "CompanyName", "$publisher\0"
      VALUE "FileDescription", "GridCraft Offline Setup\0"
      VALUE "FileVersion", "$Version\0"
      VALUE "OriginalFilename", "GridCraftSetup.exe\0"
      VALUE "ProductName", "GridCraft Setup\0"
      VALUE "ProductVersion", "$Version\0"
    END
  END
  BLOCK "VarFileInfo"
  BEGIN
    VALUE "Translation", 0x0409, 1200
  END
END
"@ | Set-Content -LiteralPath $rcFile -Encoding Unicode

& $ResourceCompiler /nologo "/fo$resFile" $rcFile
if ($LASTEXITCODE -ne 0) { throw "Resource compiler failed ($LASTEXITCODE)." }

$oldMsi = $env:GRIDCRAFT_SETUP_MSI
$oldVersion = $env:GRIDCRAFT_SETUP_VERSION
try {
  $env:GRIDCRAFT_SETUP_MSI = $msi.FullName
  $env:GRIDCRAFT_SETUP_VERSION = $Version
  & $Rustc --edition=2024 --target x86_64-pc-windows-msvc -C 'target-feature=+crt-static' -C 'opt-level=2' -C 'strip=symbols' `
    -C "link-arg=$resFile" -C 'link-arg=/MANIFEST:NO' -o $binary (Join-Path $PSScriptRoot 'setup.rs')
  if ($LASTEXITCODE -ne 0) { throw "Setup compilation failed ($LASTEXITCODE)." }
} finally {
  $env:GRIDCRAFT_SETUP_MSI = $oldMsi
  $env:GRIDCRAFT_SETUP_VERSION = $oldVersion
}

$setup = Get-Item -LiteralPath $binary
if ($setup.VersionInfo.CompanyName -cne $publisher -or $setup.VersionInfo.ProductVersion -cne $Version) {
  throw 'Setup publisher or version metadata did not match.'
}
$encoding = [Text.Encoding]::GetEncoding(28591)
$payload = $encoding.GetString([IO.File]::ReadAllBytes($msi.FullName))
$image = $encoding.GetString([IO.File]::ReadAllBytes($binary))
if (-not $image.Contains($payload)) { throw 'Setup did not embed the exact MSI payload.' }
Move-Item -LiteralPath $binary -Destination $output
Get-Item -LiteralPath $output
