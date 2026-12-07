# CloudCore SIP Client

CloudCore SIP Client is a WPF softphone from CloudCoreSoft for Windows 10 and Windows 11 on x64 PCs. It supports one SIP account and one voice call at a time. You need a SIP account from your phone provider or PBX administrator.

## Install and connect

1. Run `CloudCoreSipClientSetup.exe`. If the x64 Microsoft .NET Desktop Runtime 10 is missing, setup downloads and installs it before installing the app. This path requires an internet connection.
2. Open **CloudCore SIP Client** from the Start menu and select **⚙ Settings**. Enter the provider's SIP server, username or extension, and password. Enter a separate authentication username and choose TCP or TLS if the provider requires them. TLS applies to SIP signaling.
3. Select **Connect** in SIP settings. The dark green **✓ Connected** indicator appears after SIP registration succeeds. Select **⚙ Settings** again to return to the previous screen. On **Dial pad**, enter a number or SIP address, or use the keys to enter digits, `*`, and `#`. Select **Call** to dial. An incoming call opens the call screen so you can select **Answer** or **Decline**. The call screen shows the number or extension and starts the elapsed timer when the call is answered. Select **End call** to hang up.

The app saves the account fields on this PC. Select **Remember password on this PC** before connecting if you want Windows to save the password encrypted for your Windows user. Open the app and select **Settings → Connect** each time you want it to receive calls. To disconnect, select **Settings → Disconnect**. Calls use G.711 audio (PCMU or PCMA) and the default Windows communications microphone and speaker.

For TLS, enter the hostname and port supplied by your provider. The default TLS port is 5061. If you enter an IP address, the provider certificate must include that exact IP address. Use a number or `sip:` address for dialing.

## Call history and contacts

- **Call history** shows outgoing, incoming, and missed calls recorded by this version. Select an entry with a dialable destination and choose **Use number** to load it into the dial pad.
- **Contacts** lets you save, edit, and delete names with phone numbers, extensions, or SIP addresses. Select a contact and choose **Use number** to load its destination into the dial pad.

Call history and contacts are stored locally for your Windows user. Select **Call** on the dial pad to place the call.

## Build the installer

Use Windows with the .NET 10 SDK and the native toolchain listed in the [Baresip build instructions](Native/README.md). From this project directory, run `./Packaging/Build-Setup.ps1`. The installer is `artifacts/setup/CloudCoreSipClientSetup.exe`.

## Pre-release verification

- Run `Packaging/Verify-Packaging.ps1 -SetupPath <path-to-CloudCoreSipClientSetup.exe> -MsiPath <path-to-MSI>` to check publisher metadata. In an interactive Windows desktop session, run `Packaging/Verify-About.ps1 -AppExecutable <path-to-CloudCoreSipClient.exe>` to check the About label.
- On both Windows 10 and Windows 11 x64, install with no .NET Desktop Runtime 10 present. Confirm setup verifies and installs the prerequisite and the app opens. Repeat with a compatible runtime installed and confirm setup skips its download. Record the exact editions and builds used.
- On both systems, confirm account registration and two-way audio for outgoing and incoming calls with a real SIP account. Check decline, cancellation, hang-up, and registration failure. Check TCP or TLS if the provider uses it.

Microsoft [lists supported Windows editions for .NET 10](https://learn.microsoft.com/en-us/dotnet/core/install/windows#supported-versions). Record separately any compatibility checks on Windows 10 editions outside that list.
