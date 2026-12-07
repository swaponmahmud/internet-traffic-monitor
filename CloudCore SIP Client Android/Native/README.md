# Android SIP engine

From this directory, use PowerShell 7 on Windows with Git, `tar.exe`, and Android NDK `25.1.8937393` installed in the Android SDK.

```powershell
./Build-Engine.ps1
```

The build verifies the pinned source archives of Baresip 4.13.0, libre 4.13.0 and LibreSSL 4.4.1 before compiling. It produces an Android 8.0+ JNI library for `arm64-v8a` and `x86_64` with 16 KiB ELF segment alignment. The APK build consumes `payload/jniLibs` and `payload/assets`. Use `-SdkDirectory`, `-NdkDirectory` or `-CMakeExecutable` when those dependencies are in different locations.

The Android app runs the engine on a dedicated Java worker. Local commands and events use a loopback TCP connection bound to each engine session with a unique token. OpenSL ES provides audio input and output, and call playback uses the platform's voice stream so Android can switch between the normal communication output and the speaker. G.711 supplies PCMA and PCMU, and LibreSSL enables SIP over TLS with certificate verification configured by the app. The packaged third-party notices and ring tones are under `payload/assets/engine`.
