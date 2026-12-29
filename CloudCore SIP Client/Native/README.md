# Baresip engine build

The setup build runs `Get-Baresip.ps1` to prepare the Windows x64 engine. To build the engine before running or publishing the WPF application, run this command from the project directory.

```powershell
pwsh -File .\Native\Get-Baresip.ps1
```

Use Visual Studio 2022 Build Tools with the Desktop development with C++ workload and a Windows SDK. The build uses `git.exe` and `tar.exe` on `PATH`. On the first build it downloads the pinned Baresip 4.13.0, libre 4.13.0, LibreSSL 4.4.1 and portable CMake 3.31.12 archives over HTTPS and checks their SHA-256 values. It caches the sources and compiler output under `Native\.cache`. A matching payload manifest lets later runs reuse the existing engine.

The source build applies `libre-windows.patch` for LibreSSL compatibility, then applies `baresip-windows.patch`, `baresip-register.patch`, and `baresip-transfer.patch` to Baresip. The Baresip patches add MSVC launcher arguments, restrict the controller to the app's bound loopback socket with per-session authentication, and support registration and active-call transfer over that channel. The build links the selected modules, TLS library, and Microsoft C runtime statically. The two Baresip call sounds and the upstream license notices travel with `baresip.exe` under `Engine` in the app's build and publish directories.

The script writes the x64 payload to `Native\payload\win-x64`. For troubleshooting, each compiler and patch step writes its own log under `Native\.cache`.
