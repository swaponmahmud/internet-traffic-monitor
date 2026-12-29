# CloudCore SIP Client

CloudCore SIP Client is a WPF softphone from CloudCoreSoft for Windows 10 and Windows 11 on x64 PCs. It supports one SIP account and one voice call at a time. You need a SIP account from your phone provider or PBX administrator.

## Install and connect

1. Run `CloudCoreSipClientSetup.exe`. If the x64 Microsoft .NET Desktop Runtime 10 is missing, setup downloads and installs it before installing the app. This path requires an internet connection.
2. Open **CloudCore SIP Client** from the Start menu. Select **SIP settings** from the gear menu. Enter the provider's SIP server, username or extension, and password. Enter a separate authentication username and choose TCP or TLS if the provider requires them. TLS applies to SIP signaling.
3. Select **Connect** in SIP settings. After SIP registration succeeds, the registered extension or username appears in a badge beside **✓ Connected**. From the gear menu, select **Close SIP settings** to return to the dial pad. Enter a number or SIP address and select **Call**. The call screen shows the number or extension and starts the elapsed timer when the call is answered. Select **End call** to hang up.

Select **Remember password on this PC** before connecting to save the password encrypted for your Windows user. When you sign in, the installed client starts in the notification area next to the clock and connects with those saved credentials. You can manage automatic launch in Windows **Settings → Apps → Startup**.

Closing the window keeps the client running in the notification area. Select the tray icon to reopen it, or right-click it and select **Exit** to stop it. On an incoming call you can choose **Answer** or **Decline** on the call screen or in the notification from the tray. To end SIP registration while leaving the app open, select **Disconnect** in SIP settings. Calls use G.711 audio (PCMU or PCMA) and the default Windows communications microphone and speaker.

For TLS, enter the hostname and port supplied by your provider. The default TLS port is 5061. If you enter an IP address, the provider certificate must include that exact IP address. Use a number or `sip:` address for dialing.

After the call connects, use **Keypad** to send `0`–`9`, `*`, or `#` to an automated phone menu or to enter an extension.

To hand off a connected call, select **Transfer**, enter another extension on your SIP system, and confirm the transfer. This sends a direct transfer request. Your SIP provider or PBX must support SIP REFER. If the request is rejected, you can continue the original call.

## Call history and contacts

- **Call history** shows outgoing, incoming, and missed calls recorded by this version. Select an entry with a dialable destination and choose **Use number** to load it into the dial pad.
- **Contacts** lets you save, edit, and delete names with phone numbers, extensions, or SIP addresses. Select a contact and choose **Use number** to load its destination into the dial pad.

Call history and contacts are stored locally for your Windows user. Select **Call** on the dial pad to place the call.

## Build the installer

Use Windows with the .NET 10 SDK and the native toolchain listed in the [Baresip build instructions](Native/README.md). From this project directory, run `./Packaging/Build-Setup.ps1`. The installer is `artifacts/setup/CloudCoreSipClientSetup.exe`.

For a local installer with a custom incoming-call ringtone, run `./Packaging/Build-Setup.ps1 -RingtoneWav 'C:\path\to\ring.wav'` with a mono, 16-bit PCM WAV. This variant builds to `artifacts/setup/<version>-ringtone/CloudCoreSipClientSetup.exe`.

## Pre-release verification

- Run `Packaging/Verify-Packaging.ps1 -SetupPath <path-to-CloudCoreSipClientSetup.exe> -MsiPath <path-to-MSI>` to check publisher metadata. In an interactive Windows desktop session, run `Packaging/Verify-About.ps1 -AppExecutable <path-to-CloudCoreSipClient.exe>` to check the About label.
- On both Windows 10 and Windows 11 x64, install with no .NET Desktop Runtime 10 present. Confirm setup verifies and installs the prerequisite and the app opens. Repeat with a compatible runtime installed and confirm setup skips its download. Record the exact editions and builds used.
- On both systems, confirm account registration and two-way audio for outgoing and incoming calls with a real SIP account. Check keypad digits using an automated menu, transfer to another extension, and that a rejected transfer leaves the original call active. Check decline, cancellation, hang-up, registration failure, and TCP or TLS if the provider uses it.

Microsoft [lists supported Windows editions for .NET 10](https://learn.microsoft.com/en-us/dotnet/core/install/windows#supported-versions). Record separately any compatibility checks on Windows 10 editions outside that list.
