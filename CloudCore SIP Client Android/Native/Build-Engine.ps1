[CmdletBinding()]
param(
    [ValidateSet('arm64-v8a','x86_64')]
    [string[]] $Abi = @('arm64-v8a','x86_64'),
    [string] $SdkDirectory,
    [string] $NdkDirectory,
    [string] $CMakeExecutable
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$cache = Join-Path $PSScriptRoot '.cache'
$downloads = Join-Path $cache 'downloads'
$sources = Join-Path $cache 'sources'
$payload = Join-Path $PSScriptRoot 'payload'
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$desktopCache = Join-Path $repo 'CloudCore SIP Client\Native\.cache'
New-Item -ItemType Directory -Force -Path $downloads, $sources | Out-Null

function Get-Archive($Name, $Url, $Hash) {
    $file = Join-Path $downloads $Name
    if ((Test-Path -LiteralPath $file) -and (Get-FileHash -LiteralPath $file).Hash -eq $Hash) {
        return $file
    }
    $shared = Join-Path $desktopCache "downloads\$Name"
    if ((Test-Path -LiteralPath $shared) -and (Get-FileHash -LiteralPath $shared).Hash -eq $Hash) {
        Copy-Item -LiteralPath $shared -Destination $file -Force
    }
    else {
        $part = "$file.partial"
        Invoke-WebRequest -Uri $Url -UseBasicParsing -OutFile $part
        if ((Get-FileHash -LiteralPath $part).Hash -ne $Hash) {
            throw "Archive checksum does not match the pin: $Name"
        }
        Move-Item -LiteralPath $part -Destination $file -Force
    }
    return $file
}

function Run-Tool($Tool, $Arguments, $Name) {
    $log = Join-Path $cache "$Name.log"
    & $Tool @Arguments *> $log
    if ($LASTEXITCODE -ne 0) {
        Get-Content -LiteralPath $log -Tail 50 | Write-Host
        throw "Native build step $Name failed. See $log."
    }
}

if (!$SdkDirectory) {
    $SdkDirectory = $env:ANDROID_SDK_ROOT
    if (!$SdkDirectory) { $SdkDirectory = $env:ANDROID_HOME }
    if (!$SdkDirectory) { $SdkDirectory = Join-Path $env:LOCALAPPDATA 'Android\Sdk' }
}
if (!$NdkDirectory) { $NdkDirectory = Join-Path $SdkDirectory 'ndk\25.1.8937393' }
$toolchain = Join-Path $NdkDirectory 'build\cmake\android.toolchain.cmake'
$llvm = Join-Path $NdkDirectory 'toolchains\llvm\prebuilt\windows-x86_64'
$make = Join-Path $NdkDirectory 'prebuilt\windows-x86_64\bin\make.exe'
if (!(Test-Path -LiteralPath $toolchain -PathType Leaf) -or !(Test-Path -LiteralPath $make -PathType Leaf)) {
    throw 'Install Android NDK 25.1.8937393 or provide its Windows path with -NdkDirectory.'
}

$tar = (Get-Command tar.exe -ErrorAction Stop).Source
$git = (Get-Command git.exe -ErrorAction Stop).Source
$cmakeRelative = 'cmake-3.31.12-windows-x86_64\bin\cmake.exe'
$lock = [IO.File]::Open((Join-Path $cache 'build.lock'), 'OpenOrCreate', 'ReadWrite', 'None')
try {
    if (!$CMakeExecutable) {
        $CMakeExecutable = Join-Path $desktopCache $cmakeRelative
        if (!(Test-Path -LiteralPath $CMakeExecutable -PathType Leaf)) {
            $CMakeExecutable = Join-Path $cache $cmakeRelative
            if (!(Test-Path -LiteralPath $CMakeExecutable -PathType Leaf)) {
                $zip = Get-Archive 'cmake-3.31.12-windows-x86_64.zip' 'https://github.com/Kitware/CMake/releases/download/v3.31.12/cmake-3.31.12-windows-x86_64.zip' '0C4BAA40F28B3F8225EB3FDF6946C987B4FE901403B4EAF2FBBD9378100AAA0C'
                Run-Tool $tar @('-xf', $zip, '-C', $cache) 'extract-cmake'
            }
        }
    }

    $reArchive = Get-Archive 're-4.13.0.tar.gz' 'https://codeload.github.com/baresip/re/tar.gz/b827bcaf55a18be141ca7bcee1e22872a3a29656' 'DEAF0A726C425E18A18BE2050EB27BC5B3F3C0F35D98348DDAB08C015E52E480'
    $sipArchive = Get-Archive 'baresip-4.13.0.tar.gz' 'https://codeload.github.com/baresip/baresip/tar.gz/8a4f18c1c1b5331daa026236dcdd108deff601e8' '80E38820B7B49765A6C7C0670D162E18AB4FC14B8B2542C452D2AD473BF8A276'
    $rePatch = Join-Path $PSScriptRoot 'registration-refresh.patch'
    $reId = 'refresh-' + (Get-FileHash -LiteralPath $rePatch).Hash.Substring(0, 10)
    $reSource = Join-Path $sources "re-$reId"
    $reStamp = Join-Path $reSource '.configured'
    if (!(Test-Path -LiteralPath $reStamp)) {
        New-Item -ItemType Directory -Force -Path $reSource | Out-Null
        Run-Tool $tar @('-xf', $reArchive, '-C', $reSource, '--strip-components', '1') 'extract-libre'
        $oldCeiling = $env:GIT_CEILING_DIRECTORIES
        try {
            $env:GIT_CEILING_DIRECTORIES = $sources
            Run-Tool $git @('-C', $reSource, 'apply', '--no-index', $rePatch) 'apply-registration-refresh'
        }
        finally { $env:GIT_CEILING_DIRECTORIES = $oldCeiling }
        $regSource = Join-Path $reSource 'src\sipreg\reg.c'
        if (!(Select-String -LiteralPath $regSource -Pattern 'refresh_limit' -SimpleMatch -Quiet)) {
            throw 'The Android SIP registration refresh patch was not applied.'
        }
        Set-Content -LiteralPath $reStamp -Value $reId
    }

    $patches = 'ctrl-auth.patch', 'ctrl-register.patch', 'ctrl-dtmf.patch', 'call-transfer.patch', 'opensles-voice-stream.patch'
    $inputs = @($PSCommandPath, (Join-Path $PSScriptRoot 'bridge.c'), $rePatch) +
        @($patches | ForEach-Object { Join-Path $PSScriptRoot $_ })
    $id = (($inputs | ForEach-Object { (Get-FileHash -LiteralPath $_).Hash.Substring(0, 5) }) -join '')
    $sipSource = Join-Path $sources "sip-$id"
    $stamp = Join-Path $sipSource '.configured'
    if (!(Test-Path -LiteralPath $stamp)) {
        New-Item -ItemType Directory -Force -Path $sipSource | Out-Null
        Run-Tool $tar @('-xf', $sipArchive, '-C', $sipSource, '--strip-components', '1') 'extract-baresip'
        $oldCeiling = $env:GIT_CEILING_DIRECTORIES
        try {
            $env:GIT_CEILING_DIRECTORIES = $sources
            foreach ($patch in $patches) {
                Run-Tool $git @('-C', $sipSource, 'apply', '--no-index', (Join-Path $PSScriptRoot $patch)) "apply-$patch"
            }
        }
        finally { $env:GIT_CEILING_DIRECTORIES = $oldCeiling }

        Add-Content -LiteralPath (Join-Path $sipSource 'modules\ctrl_tcp\ctrl_tcp.c') -Encoding utf8NoBOM -Value @'

bool cloudcore_ctrl_is_bound(void);
bool cloudcore_ctrl_is_bound(void)
{
    return ctrl && ctrl->ts;
}
'@
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'bridge.c') -Destination (Join-Path $sipSource 'bridge.c')
        $cmakeSource = Join-Path $sipSource 'CMakeLists.txt'
        $content = (Get-Content -LiteralPath $cmakeSource -Raw).Replace('include(modules)', 'set(MODULES account auconv auresamp ctrl_tcp g711 menu opensles)')
        $content += @'

if(NOT TARGET opensles)
  message(FATAL_ERROR "This build requires the NDK OpenSL ES module")
endif()
add_library(cloudcore_sip_engine SHARED bridge.c)
target_link_libraries(cloudcore_sip_engine PRIVATE baresip log)
target_link_options(cloudcore_sip_engine PRIVATE -Wl,-z,max-page-size=16384)
'@
        Set-Content -LiteralPath $cmakeSource -Value $content -Encoding utf8NoBOM
        Set-Content -LiteralPath $stamp -Value $id
    }

    $sslArchive = Get-Archive 'libressl-4.4.1.tar.gz' 'https://cdn.openbsd.org/pub/OpenBSD/LibreSSL/libressl-4.4.1.tar.gz' '290CDF1B53C086255DC302F118B98602A444E9AE6D11E9BFDD8C9B1B60AA3A22'
    $sslSource = Join-Path $sources 'ssl'
    if (!(Test-Path -LiteralPath (Join-Path $sslSource 'CMakeLists.txt'))) {
        New-Item -ItemType Directory -Force -Path $sslSource | Out-Null
        Run-Tool $tar @('-xf', $sslArchive, '-C', $sslSource, '--strip-components', '1') 'extract-libressl'
    }

    $licenses = Join-Path $payload 'assets\engine\licenses'
    $sounds = Join-Path $payload 'assets\engine\sounds'
    New-Item -ItemType Directory -Force -Path $licenses, $sounds | Out-Null
    Copy-Item -LiteralPath (Join-Path $sipSource 'LICENSE') -Destination (Join-Path $licenses 'Baresip.txt') -Force
    Copy-Item -LiteralPath (Join-Path $reSource 'LICENSE') -Destination (Join-Path $licenses 'libre.txt') -Force
    Copy-Item -LiteralPath (Join-Path $sslSource 'COPYING') -Destination (Join-Path $licenses 'LibreSSL.txt') -Force
    foreach ($sound in 'ring.wav', 'ringback.wav') {
        Copy-Item -LiteralPath (Join-Path $sipSource "share\$sound") -Destination (Join-Path $sounds $sound) -Force
    }

    $families = @{ 'arm64-v8a' = 'aarch64-linux-android'; 'x86_64' = 'x86_64-linux-android' }
    $sysroot = Join-Path $llvm 'sysroot'
    $strip = Join-Path $llvm 'bin\llvm-strip.exe'
    $jobs = [Math]::Min([Environment]::ProcessorCount, 8)
    foreach ($architecture in $Abi) {
        $base = Join-Path $cache "$architecture-tls"
        $options = @('-G', 'MinGW Makefiles', "-DCMAKE_MAKE_PROGRAM:FILEPATH=$make",
            "-DCMAKE_TOOLCHAIN_FILE:FILEPATH=$toolchain", "-DANDROID_ABI=$architecture",
            '-DANDROID_PLATFORM=android-26', '-DANDROID_STL=c++_static', '-DCMAKE_BUILD_TYPE=Release',
            '-DCMAKE_POSITION_INDEPENDENT_CODE=ON', '-DCMAKE_POLICY_VERSION_MINIMUM=3.10')
        $sslBuild = Join-Path $base 'ssl-build'
        $sslInstall = Join-Path $base 'ssl'
        Write-Host "Building LibreSSL for $architecture."
        Run-Tool $CMakeExecutable (@('-S', $sslSource, '-B', $sslBuild) + $options +
            @('-DLIBRESSL_TESTS=OFF', '-DLIBRESSL_APPS=OFF', '-DENABLE_ASM=OFF', '-DBUILD_SHARED_LIBS=OFF',
              "-DCMAKE_INSTALL_PREFIX:PATH=$sslInstall")) "$architecture-ssl-configure"
        Run-Tool $CMakeExecutable @('--build', $sslBuild, '--parallel', $jobs) "$architecture-ssl-build"
        Run-Tool $CMakeExecutable @('--install', $sslBuild) "$architecture-ssl-install"
        $tlsOptions = @('-DUSE_OPENSSL=ON', '-DUSE_TLS1_3_PHA=OFF', '-DOPENSSL_USE_STATIC_LIBS=ON',
            "-DOPENSSL_ROOT_DIR:PATH=$sslInstall",
            "-DOPENSSL_INCLUDE_DIR:PATH=$(Join-Path $sslInstall 'include')",
            "-DOPENSSL_SSL_LIBRARY:FILEPATH=$(Join-Path $sslInstall 'lib\libssl.a')",
            "-DOPENSSL_CRYPTO_LIBRARY:FILEPATH=$(Join-Path $sslInstall 'lib\libcrypto.a')")

        $reBuild = Join-Path $base "re-build-$reId"
        $reInstall = Join-Path $base "re-$reId"
        Write-Host "Building libre for $architecture."
        Run-Tool $CMakeExecutable (@('-S', $reSource, '-B', $reBuild) + $options + $tlsOptions +
            @('-DLIBRE_BUILD_SHARED=OFF', '-DLIBRE_BUILD_STATIC=ON',
              "-DCMAKE_INSTALL_PREFIX:PATH=$reInstall")) "$architecture-re-configure"
        Run-Tool $CMakeExecutable @('--build', $reBuild, '--target', 're', '--parallel', $jobs) "$architecture-re-build"
        Run-Tool $CMakeExecutable @('--install', $reBuild) "$architecture-re-install"

        $sipBuild = Join-Path $base "sip-build-$id"
        $ndkTriple = $families[$architecture]
        Write-Host "Building the Baresip JNI engine for $architecture."
        Run-Tool $CMakeExecutable (@('-S', $sipSource, '-B', $sipBuild) + $options + $tlsOptions +
            @('-DSTATIC=ON',
              "-Dre_DIR:PATH=$(Join-Path $reInstall 'lib\cmake\re')",
              "-DRE_INCLUDE_DIR:PATH=$(Join-Path $reInstall 'include\re')",
              "-DRE_LIBRARY:FILEPATH=$(Join-Path $reInstall 'lib\libre.a')",
              "-DOPENSLES_INCLUDE_DIR:PATH=$(Join-Path $sysroot 'usr\include')",
              "-DOPENSLES_LIBRARY:FILEPATH=$(Join-Path $sysroot "usr\lib\$ndkTriple\26\libOpenSLES.so")")) "$architecture-sip-configure"
        Run-Tool $CMakeExecutable @('--build', $sipBuild, '--target', 'cloudcore_sip_engine', '--parallel', $jobs) "$architecture-sip-build"
        $abiDirectory = Join-Path $payload "jniLibs\$architecture"
        New-Item -ItemType Directory -Force -Path $abiDirectory | Out-Null
        $library = Join-Path $sipBuild 'libcloudcore_sip_engine.so'
        $stagedLibrary = Join-Path $sipBuild 'libcloudcore_sip_engine.stripped.so'
        Run-Tool $strip @('--strip-unneeded', '-o', $stagedLibrary, $library) "$architecture-sip-strip"
        Copy-Item -LiteralPath $stagedLibrary -Destination (Join-Path $abiDirectory 'libcloudcore_sip_engine.so') -Force
    }
}
finally {
    $lock.Dispose()
}
