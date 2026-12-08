[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$SignTool,
    [Parameter(Mandatory)][string]$CertificateThumbprint,
    [Parameter(Mandatory)][uri]$TimestampUrl,
    [switch]$MachineCertificateStore,
    [string]$DotNet = (Join-Path $PSScriptRoot '..\.sdk\dotnet.exe')
)

$ErrorActionPreference = 'Stop'

function Test-PortableExecutable([string]$Path) {
    $stream = [IO.File]::OpenRead($Path)
    $reader = [IO.BinaryReader]::new($stream)
    try {
        if ($stream.Length -lt 64 -or $reader.ReadUInt16() -ne 0x5A4D) { return $false }
        $stream.Position = 60
        $header = $reader.ReadInt32()
        if ($header -lt 64 -or $header -gt ($stream.Length - 4)) { return $false }
        $stream.Position = $header
        return $reader.ReadUInt32() -eq 0x4550
    } finally {
        $reader.Dispose()
    }
}

function Sign-ReleaseFile([string]$Path) {
    & $SignTool sign @certificateOptions /fd SHA256 /tr $TimestampUrl.AbsoluteUri /td SHA256 $Path
    if ($LASTEXITCODE -ne 0) { throw "Signing or timestamping failed for $Path." }
    $signature = Get-AuthenticodeSignature -LiteralPath $Path
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Thumbprint -ne $thumbprint -or
        -not $signature.TimeStamperCertificate) {
        throw "Publisher signature or timestamp did not verify for $Path."
    }
}

$thumbprint = $CertificateThumbprint -replace '\s', ''
if ($thumbprint -notmatch '^[0-9a-fA-F]{40}$') { throw 'Provide the code-signing certificate thumbprint.' }
if (-not $TimestampUrl.IsAbsoluteUri -or $TimestampUrl.Scheme -notin @('http', 'https')) {
    throw 'Provide the RFC 3161 timestamping URL from your code-signing provider.'
}
$scope = if ($MachineCertificateStore) { 'LocalMachine' } else { 'CurrentUser' }
$cert = Get-Item -LiteralPath "Cert:\$scope\My\$thumbprint"
if (-not $cert.HasPrivateKey -or $cert.NotAfter -le (Get-Date) -or $cert.NotBefore -gt (Get-Date) -or
    $cert.Subject -eq $cert.Issuer -or $cert.EnhancedKeyUsageList.ObjectId -notcontains '1.3.6.1.5.5.7.3.3') {
    throw 'A current CA-issued code-signing certificate with an accessible private key is required.'
}
$certificateOptions = @('/sha1', $thumbprint, '/s', 'My')
if ($MachineCertificateStore) { $certificateOptions += '/sm' }
$SignTool = (Get-Command $SignTool -CommandType Application).Source
$DotNet = (Get-Command $DotNet -CommandType Application).Source

$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$artifacts = Join-Path $root 'artifacts'
[xml]$brand = Get-Content -LiteralPath (Join-Path $root 'InternetTrafficMonitor.Core\Brand.props') -Raw
$payload = Join-Path $artifacts "release-$($brand.Project.PropertyGroup.Version)"
$app = Join-Path $payload 'store-app'
$capture = Join-Path $payload 'service'
if (-not (Test-Path -LiteralPath (Join-Path $app 'InternetTrafficMonitor.exe') -PathType Leaf) -or
    -not (Test-Path -LiteralPath (Join-Path $capture 'InternetTrafficMonitor.Capture.exe') -PathType Leaf)) {
    throw 'Publish the Store desktop and capture service payloads before signing.'
}

$staging = Join-Path $artifacts ('store-signing\' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $staging -Force | Out-Null
Copy-Item -LiteralPath $app, $capture -Destination $staging -Recurse
$stagedApp = Join-Path $staging 'store-app'
$stagedCapture = Join-Path $staging 'service'
foreach ($file in Get-ChildItem -LiteralPath $stagedApp, $stagedCapture -File -Recurse) {
    if (-not (Test-PortableExecutable $file.FullName)) { continue }
    $signature = Get-AuthenticodeSignature -LiteralPath $file.FullName
    if ($signature.Status -eq 'Valid' -and $signature.SignatureType -eq 'Authenticode') { continue }
    if ($signature.Status -ne 'NotSigned') {
        throw "Unexpected signature status on $($file.FullName): $($signature.Status) / $($signature.SignatureType)."
    }
    Sign-ReleaseFile $file.FullName
}

if (Test-Path -LiteralPath (Join-Path $root '.sdk\packages')) {
    $env:NUGET_PACKAGES = Join-Path $root '.sdk\packages'
    $env:DOTNET_CLI_HOME = Join-Path $root '.sdk'
}
$output = Join-Path $staging 'package'
$intermediates = (Join-Path $staging 'obj') + '/'
$project = Join-Path $PSScriptRoot 'InternetTrafficMonitor.Installer.wixproj'
$buildOptions = @('-p:StoreRelease=true', "-p:AppPayloadDirectory=$stagedApp", "-p:CapturePayloadDirectory=$stagedCapture",
    "-p:IntermediateOutputPath=$intermediates")
& $DotNet build $project -c Release --no-restore --nologo -o $output @buildOptions
if ($LASTEXITCODE -ne 0) { throw 'WiX failed to build the MSI with the signed payload.' }
$msi = Get-ChildItem -LiteralPath $output -Filter '*.msi' -File
if (@($msi).Count -ne 1) { throw 'Expected exactly one installer from WiX.' }
Sign-ReleaseFile $msi.FullName
& $SignTool verify /pa /all /tw $msi.FullName
if ($LASTEXITCODE -ne 0) { throw 'The final installer signature did not pass SignTool verification.' }
Get-FileHash -LiteralPath $msi.FullName -Algorithm SHA256
