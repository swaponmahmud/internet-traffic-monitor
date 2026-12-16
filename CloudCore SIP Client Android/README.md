# CloudCore SIP Client for Android

CloudCore SIP Client is a SIP voice app from CloudCoreSoft for Android 8.0 and later. The APK supports ARM64 and x86-64. It keeps its own settings, call history, and contacts on the phone.

## Install and connect

1. Open the versioned APK under `artifacts/apk/` on your phone and install it.
2. Tap the gear icon and select **SIP account**. Enter the SIP server and port, username or extension, and password. For example, if your provider uses UDP port 5080, enter your server as `sip.example.com:5080` and select **UDP**.
3. Select **Connect** and allow microphone and notification access for voice calls and incoming call alerts.
4. When **✓ Connected** and the badge showing your registered extension appear, return to the dial pad and enter a number or SIP address. Select **Call** to dial. The call timer starts when the other party answers.

Open the gear menu and select **Call alerts** to check Android's settings for incoming calls. Allow app notifications and enable pop-up alerts for the **Incoming SIP calls** category. On Android 14 and later, enable **Full-screen alerts** to open the incoming call screen when the phone is locked or the display is off. When the phone is unlocked, Android can show **Answer** and **Decline** in a heads-up notification.

If the dial pad shows **Enable lock-screen calls**, open it to grant full-screen access. Let the **Incoming SIP calls** category appear on the lock screen.

## Background calls

While connected, the app keeps a SIP connection notification and refreshes registration in the background. It reconnects automatically after a temporary server or network interruption, including when switching between Wi-Fi, mobile data, and a VPN. Choose **Disconnect** in SIP account settings to stop the connection and retries.

Open the gear menu and choose **Call alerts → Battery optimization settings**. In Android settings, select CloudCore SIP Client and choose **Don't optimize** or **Unrestricted**, depending on your phone. This lets an active SIP session keep running when the screen is off. The phone may use more battery while waiting for calls. Open the app again after Android's **Force stop** command.

Incoming calls use the phone's **Ring volume** through its loudspeaker. During an answered call, tap **Speaker** to switch call audio to loudspeaker, then tap it again to restore normal call routing.

After the call connects, use **Keypad** to send `0`–`9`, `*`, or `#` to an automated phone menu or to enter an extension. The keypad is also available when you answer from the lock screen.

To hand off a connected call, tap **Transfer**, enter another extension on your SIP system, and tap **Send transfer**. This sends a direct transfer request. Your SIP provider or PBX must support SIP REFER. If the request is rejected, you can continue the original call.

Select **Remember password on this phone** to save the password encrypted using Android Keystore and let the app restore an active connection after Android restarts its service. **Calls** and **Contacts** can load a number into the dial pad. The gear menu contains **About**, with the publisher and its website.

Registering the same extension on both Windows and Android at the same time requires a SIP provider that allows multiple contacts for that extension.

## Build

Use Android SDK Platform 36 and Build Tools 36.0.0, a JDK 17 or newer, and the pinned native toolchain described in [Native/README.md](Native/README.md). On Windows, first run `pwsh -File .\Native\Build-Engine.ps1`, then run `pwsh -File .\Build-Apk.ps1` from this directory. With required Gradle dependencies already cached, use `-Offline`.

The build emits the signed APK under `artifacts/apk/`. Keep the locally generated signing key and its protected password file to build updates that install over this APK. These files are excluded from source control.

Build a local APK with a custom incoming ringtone using `pwsh -File .\Build-Apk.ps1 -RingtoneWav <path-to-16-bit-PCM-WAV>`. The APK filename ends in `-Ringtone.apk`. The supplied sound plays on incoming SIP calls, including while the registered app runs in the background.

Run `pwsh -File .\Test-Apk.ps1 -ApkPath <path-to-apk>` with an Android emulator connected to validate package metadata, the APK signature and alignment, and the visible About publisher. Use `-PackageOnly` to verify the package without an emulator.

## Changes in 0.1.13

- Refresh SIP registration more frequently and reconnect after temporary network and server failures.
- Surface Android background battery settings for incoming calls with the screen off.

## Changes in 0.1.12

- Added direct transfer to another SIP extension from a connected call, including calls answered on the lock screen.

## Changes in 0.1.11

- Added an in-call keypad for sending DTMF to automated phone menus and extensions.

## Changes in 0.1.10

- Associate the incoming call notification with the running SIP foreground service for compatibility with Android's call notification ranking. Refresh the alert if the screen turns off during ringing.

## Changes in 0.1.9

- Post the incoming alert separately from the SIP connection when full-screen access is available. Refresh the alert if the screen turns off during ringing.
- Show the last incoming alert's Android permission or presentation status in **Call alerts** without sharing caller or account details.

## Changes in 0.1.8

- Show the incoming caller's SIP number or extension on the full-screen call view, including while the phone is locked. Android's notification privacy settings continue to control the separate notification.

## Changes in 0.1.5

- Show the registered SIP extension as a compact badge beside **✓ Connected**.

## Changes in 0.1.4

- Show the registered SIP extension beside **✓ Connected**.
- Improve incoming call presentation on a locked or sleeping screen and show a privacy-safe incoming call notification when Android hides caller details.
- Add a direct shortcut to grant lock-screen call access and a setting link for calls delayed by battery optimization.

## Changes in 0.1.3

- Added a locked-screen incoming call view, a direct Answer action, and shortcuts to Android's call alert settings.
- Incoming ringing uses Android's ringtone audio stream. The call audio route switches to the normal call device on answer and supports the Speaker control during the call.

## Changes in 0.1.2

- Added a local build option for a custom incoming-call ringtone.
