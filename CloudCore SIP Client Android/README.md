# CloudCore SIP Client for Android

CloudCore SIP Client is a SIP voice app from CloudCoreSoft for Android 8.0 and later. The APK supports ARM64 and x86-64. It keeps its own settings, call history, and contacts on the phone.

## Install and connect

1. Open `artifacts/apk/CloudCoreSipClient-Android-0.1.1.apk` on your phone and install it.
2. Tap the gear icon and select **SIP account**. Enter the SIP server and port, username or extension, and password. For example, if your provider uses UDP port 5080, enter your server as `sip.example.com:5080` and select **UDP**.
3. Select **Connect** and allow microphone and notification access for voice calls and incoming call alerts.
4. When **✓ Connected** appears, return to the dial pad and enter a number or SIP address. Select **Call** to dial. The call timer starts when the other party answers.

When the app is in the background, Android can display **Answer** and **Decline** in an incoming call notification. Allow notifications and keep the **Incoming SIP calls** category enabled to see these alerts. Tap **Speaker** during a connected call to switch to loudspeaker. Tap it again to return to the normal call audio route.

Select **Remember password on this phone** to save the password encrypted using Android Keystore. **Calls** and **Contacts** can load a number into the dial pad. The gear menu contains **About**, with the publisher and its website.

Registering the same extension on both Windows and Android at the same time requires a SIP provider that allows multiple contacts for that extension.

After switching between Wi-Fi, mobile data, or a VPN, use **Disconnect** and **Connect** to refresh the SIP session.

## Build

Use Android SDK Platform 36 and Build Tools 36.0.0, a JDK 17 or newer, and the pinned native toolchain described in [Native/README.md](Native/README.md). On Windows, first run `pwsh -File .\Native\Build-Engine.ps1`, then run `pwsh -File .\Build-Apk.ps1` from this directory. With required Gradle dependencies already cached, use `-Offline`.

The build emits the signed APK under `artifacts/apk/`. Keep the locally generated signing key and its protected password file to build updates that install over this APK. These files are excluded from source control.

Run `pwsh -File .\Test-Apk.ps1 -ApkPath .\artifacts\apk\CloudCoreSipClient-Android-0.1.1.apk` with an Android emulator connected to validate package metadata, the APK signature and alignment, and the visible About publisher. Use `-PackageOnly` to verify the package without an emulator.
