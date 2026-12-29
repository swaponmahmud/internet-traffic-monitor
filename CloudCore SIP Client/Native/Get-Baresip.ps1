[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$cache = Join-Path $PSScriptRoot '.cache'
$downloads = Join-Path $cache 'downloads'
$upstream = Join-Path $cache 'upstream'
$payload = Join-Path $PSScriptRoot 'payload\win-x64'
$patches = @('baresip-windows.patch', 'baresip-register.patch', 'baresip-transfer.patch')
$librePatch = 'libre-windows.patch'
$resourceFileName = 'cloudcore-version.rc'
$payloadFiles = @(
    'baresip.exe', 'sounds\ring.wav', 'sounds\ringback.wav',
    'licenses\Baresip.txt', 'licenses\libre.txt', 'licenses\LibreSSL.txt'
)

function Get-VerifiedDownload($Name, $Uri, $Sha256) {
    $archive = Join-Path $downloads $Name
    if (!(Test-Path -LiteralPath $archive -PathType Leaf) -or
        (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne $Sha256) {
        $partial = "$archive.partial"
        Invoke-WebRequest -Uri $Uri -UseBasicParsing -OutFile $partial
        if ((Get-FileHash -LiteralPath $partial -Algorithm SHA256).Hash -ne $Sha256) {
            throw "The SHA-256 checksum for $Name did not match its pin."
        }
        Move-Item -LiteralPath $partial -Destination $archive -Force
    }
    return $archive
}

function Invoke-Native($Program, $Arguments, $LogName) {
    $log = Join-Path $cache "$LogName.log"
    & $Program @Arguments *> $log
    if ($LASTEXITCODE -ne 0) {
        Get-Content -LiteralPath $log -Tail 30 | Write-Host
        throw "$LogName failed. See $log."
    }
}

function Use-MsvcEnvironment {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (!(Test-Path -LiteralPath $vswhere -PathType Leaf)) {
        throw 'Install Visual Studio 2022 Build Tools with Desktop development with C++ and a Windows SDK.'
    }

    $vs = & $vswhere -latest -products '*' -version '[17.0,18.0)' `
        -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
    if ($LASTEXITCODE -ne 0 -or !$vs) {
        throw 'Visual Studio 2022 x64 C++ build tools were not found.'
    }

    $vcvars = Join-Path $vs 'VC\Auxiliary\Build\vcvars64.bat'
    $variables = & "$env:SystemRoot\System32\cmd.exe" /d /c "`"$vcvars`" >nul && set"
    if ($LASTEXITCODE -ne 0) { throw 'Could not initialize the Visual Studio x64 build environment.' }
    foreach ($line in $variables) {
        if ($line -match '^([^=]+)=(.*)$') {
            [Environment]::SetEnvironmentVariable($Matches[1], $Matches[2], 'Process')
        }
    }

    # Some Build Tools installations omit the UCRT paths from vcvars.
    if ($env:WindowsSdkDir -and $env:WindowsSDKVersion) {
        $sdkVersion = $env:WindowsSDKVersion.TrimEnd('\')
        $ucrtInclude = Join-Path $env:WindowsSdkDir "Include\$sdkVersion\ucrt"
        $ucrtLib = Join-Path $env:WindowsSdkDir "Lib\$sdkVersion\ucrt\x64"
        if ((Test-Path -LiteralPath $ucrtInclude -PathType Container) -and
            (Test-Path -LiteralPath $ucrtLib -PathType Container)) {
            $env:INCLUDE += ";$ucrtInclude"
            $env:LIB += ";$ucrtLib"
        }
    }
}

New-Item -ItemType Directory -Path $cache, $downloads, $upstream -Force | Out-Null
$lock = [System.IO.File]::Open((Join-Path $cache 'build.lock'), 'OpenOrCreate', 'ReadWrite', 'None')
try {
    $inputs = @($PSCommandPath) + ($patches + $librePatch + $resourceFileName | ForEach-Object { Join-Path $PSScriptRoot $_ })
    $inputHashes = @(foreach ($inputFile in $inputs) {
        (Get-FileHash -LiteralPath $inputFile -Algorithm SHA256).Hash
    })
    $stamp = Join-Path $payload 'build-manifest.json'
    if (Test-Path -LiteralPath $stamp -PathType Leaf) {
        try {
            $prior = Get-Content -LiteralPath $stamp -Raw | ConvertFrom-Json
            if (($prior.inputs -join '|') -eq ($inputHashes -join '|')) {
                $actual = @(foreach ($file in $payloadFiles) {
                    (Get-FileHash -LiteralPath (Join-Path $payload $file) -Algorithm SHA256).Hash
                })
                if (($prior.files -join '|') -eq ($actual -join '|')) {
                    Write-Host "Baresip 4.13.0 payload is ready at $payload"
                    return
                }
            }
        } catch {
            Write-Verbose 'The previous payload manifest could not be validated.'
        }
    }

    Use-MsvcEnvironment
    $tar = (Get-Command tar.exe -ErrorAction Stop).Source
    $git = (Get-Command git.exe -ErrorAction Stop).Source
    $cmake = Join-Path $cache 'cmake-3.31.12-windows-x86_64\bin\cmake.exe'
    if (!(Test-Path -LiteralPath $cmake -PathType Leaf)) {
        $cmakeArchive = Get-VerifiedDownload 'cmake-3.31.12-windows-x86_64.zip' `
            'https://github.com/Kitware/CMake/releases/download/v3.31.12/cmake-3.31.12-windows-x86_64.zip' `
            '0C4BAA40F28B3F8225EB3FDF6946C987B4FE901403B4EAF2FBBD9378100AAA0C'
        Invoke-Native $tar @('-xf', $cmakeArchive, '-C', $cache) 'extract-cmake'
    }

    $sslArchive = Get-VerifiedDownload 'libressl-4.4.1.tar.gz' `
        'https://cdn.openbsd.org/pub/OpenBSD/LibreSSL/libressl-4.4.1.tar.gz' `
        '290CDF1B53C086255DC302F118B98602A444E9AE6D11E9BFDD8C9B1B60AA3A22'
    $reCommit = 'b827bcaf55a18be141ca7bcee1e22872a3a29656'
    $reArchive = Get-VerifiedDownload 're-4.13.0.tar.gz' `
        "https://codeload.github.com/baresip/re/tar.gz/$reCommit" `
        'DEAF0A726C425E18A18BE2050EB27BC5B3F3C0F35D98348DDAB08C015E52E480'
    $baresipCommit = '8a4f18c1c1b5331daa026236dcdd108deff601e8'
    $baresipArchive = Get-VerifiedDownload 'baresip-4.13.0.tar.gz' `
        "https://codeload.github.com/baresip/baresip/tar.gz/$baresipCommit" `
        '80E38820B7B49765A6C7C0670D162E18AB4FC14B8B2542C452D2AD473BF8A276'

    $sslSource = Join-Path $upstream 'libressl-4.4.1'
    $reSource = Join-Path $upstream "re-$reCommit"
    $buildId = $inputHashes[0].Substring(0, 10) + $inputHashes[1].Substring(0, 10) + $inputHashes[2].Substring(0, 10)
    $baresipSource = Join-Path $upstream "baresip-$buildId"
    New-Item -ItemType Directory -Path $baresipSource -Force | Out-Null
    Invoke-Native $tar @('-xf', $sslArchive, '-C', $upstream) 'extract-libressl'
    Invoke-Native $tar @('-xf', $reArchive, '-C', $upstream) 'extract-libre'
    Invoke-Native $tar @('-xf', $baresipArchive, '-C', $baresipSource, '--strip-components', '1') 'extract-baresip'
    $priorCeiling = $env:GIT_CEILING_DIRECTORIES
    try {
        # Apply the patches as an unpacked source tarball outside the parent Git repository.
        $env:GIT_CEILING_DIRECTORIES = $upstream
        Invoke-Native $git @('-C', $reSource, 'apply', '--no-index',
            (Join-Path $PSScriptRoot $librePatch)) 'apply-libre-windows'
        foreach ($patch in $patches) {
            $patchPath = Join-Path $PSScriptRoot $patch
            Invoke-Native $git @('-C', $baresipSource, 'apply', '--no-index', $patchPath) "apply-$patch"
        }
    } finally {
        $env:GIT_CEILING_DIRECTORIES = $priorCeiling
    }
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $resourceFileName) `
        -Destination (Join-Path $baresipSource "src\$resourceFileName")

    $generator = @('-G', 'NMake Makefiles', '-DCMAKE_BUILD_TYPE=Release', '-DCMAKE_MSVC_RUNTIME_LIBRARY=MultiThreaded')
    $sslBuild = Join-Path $cache 'libressl-nmake'
    $sslInstall = Join-Path $cache 'ssl-install'
    Write-Host 'Building LibreSSL 4.4.1.'
    $sslOptions = @('-DLIBRESSL_TESTS=OFF', '-DBUILD_SHARED_LIBS=OFF', '-DLIBRESSL_APPS=OFF', '-DENABLE_ASM=OFF',
        '-DUSE_STATIC_MSVC_RUNTIMES=ON', "-DCMAKE_INSTALL_PREFIX:PATH=$sslInstall")
    Invoke-Native $cmake (@('-S', $sslSource, '-B', $sslBuild) + $generator + $sslOptions) 'libressl-configure'
    Invoke-Native $cmake @('--build', $sslBuild, '--config', 'Release') 'libressl-build'
    Invoke-Native $cmake @('--install', $sslBuild, '--config', 'Release') 'libressl-install'

    $tlsOptions = @('-DUSE_OPENSSL=ON', '-DUSE_TLS1_3_PHA=OFF', '-DOPENSSL_USE_STATIC_LIBS=ON',
        "-DOPENSSL_ROOT_DIR:PATH=$sslInstall", "-DOPENSSL_INCLUDE_DIR:PATH=$(Join-Path $sslInstall 'include')",
        "-DOPENSSL_SSL_LIBRARY:FILEPATH=$(Join-Path $sslInstall 'lib\ssl.lib')",
        "-DOPENSSL_CRYPTO_LIBRARY:FILEPATH=$(Join-Path $sslInstall 'lib\crypto.lib')")
    $reBuild = Join-Path $cache 're-nmake'
    $reInstall = Join-Path $cache 're-install'
    Write-Host 'Building libre 4.13.0.'
    $reOptions = @('-DLIBRE_BUILD_SHARED=OFF', '-DLIBRE_BUILD_STATIC=ON', "-DCMAKE_INSTALL_PREFIX:PATH=$reInstall")
    Invoke-Native $cmake (@('-S', $reSource, '-B', $reBuild) + $generator + $tlsOptions + $reOptions) 'libre-configure'
    Invoke-Native $cmake @('--build', $reBuild, '--config', 'Release', '--target', 're') 'libre-build'
    Invoke-Native $cmake @('--install', $reBuild, '--config', 'Release') 'libre-install'

    $baresipBuild = Join-Path $cache "baresip-build-$buildId"
    $baresipOptions = @('-DSTATIC=ON', "-Dre_DIR:PATH=$(Join-Path $reInstall 'lib\cmake\re')",
        "-DRE_INCLUDE_DIR:PATH=$(Join-Path $reInstall 'include\re')",
        "-DRE_LIBRARY:FILEPATH=$(Join-Path $reInstall 'lib\re-static.lib')")
    Write-Host 'Building Baresip 4.13.0.'
    Invoke-Native $cmake (@('-S', $baresipSource, '-B', $baresipBuild) + $generator + $tlsOptions + $baresipOptions) 'baresip-configure'
    Invoke-Native $cmake @('--build', $baresipBuild, '--config', 'Release', '--target', 'baresip_exe') 'baresip-build'

    $sources = @(
        (Join-Path $baresipBuild 'baresip.exe'),
        (Join-Path $baresipSource 'share\ring.wav'),
        (Join-Path $baresipSource 'share\ringback.wav'),
        (Join-Path $baresipSource 'LICENSE'),
        (Join-Path $reSource 'LICENSE'),
        (Join-Path $sslSource 'COPYING')
    )
    New-Item -ItemType Directory -Path (Join-Path $payload 'sounds'), (Join-Path $payload 'licenses') -Force | Out-Null
    $fileHashes = @(for ($i = 0; $i -lt $payloadFiles.Count; $i++) {
        $target = Join-Path $payload $payloadFiles[$i]
        Copy-Item -LiteralPath $sources[$i] -Destination $target -Force
        (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash
    })
    @{ inputs = $inputHashes; files = $fileHashes } | ConvertTo-Json | Set-Content -LiteralPath $stamp -Encoding UTF8
    Write-Host "Baresip 4.13.0 payload is ready at $payload"
} finally {
    $lock.Dispose()
}
