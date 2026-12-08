[CmdletBinding()]
param([Parameter(Mandatory)][string]$Destination)

$ErrorActionPreference = 'Stop'
$projectDirectory = Split-Path -Parent $PSScriptRoot
$cache = (New-Item -ItemType Directory -Path (Join-Path $projectDirectory 'obj\dependencies') -Force).FullName
$engine = (Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Dependencies.json') -Raw | ConvertFrom-Json).sevenZip

function Get-VerifiedAsset($Asset) {
    if ($Asset.file -cnotmatch '^7z[0-9]+-(x64\.msi|src\.tar\.xz)$' -or
        $Asset.sha256 -cnotmatch '^[0-9a-f]{64}$' -or $engine.version -cnotmatch '^\d+\.\d+$') {
        throw 'Invalid 7-Zip dependency lock.'
    }

    $path = Join-Path $cache $Asset.file
    if (Test-Path -LiteralPath $path -PathType Leaf) {
        if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ine $Asset.sha256) {
            throw "The cached file has an incorrect checksum. Remove it and retry: $path"
        }
        return $path
    }

    $temp = "$path.$([guid]::NewGuid().ToString('N')).partial"
    try {
        $uri = "https://github.com/ip7z/7zip/releases/download/$($engine.version)/$($Asset.file)"
        Write-Host "Downloading $uri"
        Invoke-WebRequest -UseBasicParsing -Uri $uri -OutFile $temp -TimeoutSec 120
        if ((Get-FileHash -LiteralPath $temp -Algorithm SHA256).Hash -ine $Asset.sha256) {
            throw "The downloaded $($Asset.file) did not match the pinned SHA-256."
        }
        Move-Item -LiteralPath $temp -Destination $path -Force
        return $path
    } finally {
        if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Force }
    }
}

$msi = Get-VerifiedAsset $engine.msi
$source = Get-VerifiedAsset $engine.source
$image = Join-Path $cache ('image-' + [guid]::NewGuid().ToString('N'))
$log = "$image.log"
$msiexec = Join-Path $env:WINDIR 'System32\msiexec.exe'

try {
    # Administrative extraction writes an image beneath obj. It does not install 7-Zip.
    $arguments = "/a `"$msi`" TARGETDIR=`"$image`" /qn /norestart /l*v `"$log`""
    $process = Start-Process -FilePath $msiexec -ArgumentList $arguments -Wait -PassThru -WindowStyle Hidden
    if ($process.ExitCode -ne 0) {
        throw "Could not extract the official 7-Zip MSI (exit $($process.ExitCode)). See $log"
    }

    $payload = Join-Path $image 'Files\7-Zip'
    $files = @('7z.exe', '7z.dll', '7z.sfx', 'License.txt')
    foreach ($name in $files) {
        if (-not (Test-Path -LiteralPath (Join-Path $payload $name) -PathType Leaf)) {
            throw "The pinned 7-Zip distribution does not contain $name."
        }
    }

    $target = (New-Item -ItemType Directory -Path $Destination -Force).FullName
    foreach ($name in $files) {
        Copy-Item -LiteralPath (Join-Path $payload $name) -Destination $target -Force
    }
    # Provide the unchanged corresponding source and its full license with the binary.
    Copy-Item -LiteralPath $source -Destination $target -Force
    Get-Item -LiteralPath (Join-Path $target '7z.exe')
} finally {
    if (Test-Path -LiteralPath $image -PathType Container) {
        $resolved = (Resolve-Path -LiteralPath $image).Path
        if ((Split-Path -Parent $resolved) -ieq $cache -and
            (Split-Path -Leaf $resolved) -cmatch '^image-[a-f0-9]{32}$') {
            Remove-Item -LiteralPath $resolved -Recurse -Force
        }
    }
}
