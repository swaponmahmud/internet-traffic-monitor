# CloudCore SIP Client release notes

## 0.1.12

- Added direct transfer from a connected call to another SIP extension.

## 0.1.11

- Added an in-call keypad for sending DTMF to automated phone menus and extensions.

## 0.1.8

- Shows the registered SIP extension or username in a badge beside **✓ Connected**.

## 0.1.7

- Added an installer build option for a custom incoming-call ringtone WAV. The local ringtone build includes the supplied telephone ring.

## 0.1.6

- Use the gear icon to open SIP account settings or About.
- Closing the window keeps the SIP client running in the Windows notification area. Open it again from the tray icon or choose **Exit** to stop the app.
- Setup adds CloudCore SIP Client to Windows Startup Apps. At sign-in it starts in the notification area and connects when the current Windows user has a saved SIP password.
- Answer or decline incoming calls from the call screen, the tray menu or the incoming call window.

## 0.1.5

- Show the number, extension, or SIP username on the call screen. The dial entry field returns after the call ends.
- Start the elapsed call timer when the call is answered and reset it when the call ends.
- Added a new icon for the app, installer, and Start menu shortcut.

## 0.1.4

- Gave **SIP settings** a separate page for the account and connection controls.
- Added local call history for outgoing, incoming, and missed calls, plus a contacts list with add, edit, and delete controls. Both lists can load a number into the dial pad.
- Changed **✓ Connected** to white text on a dark green background.

## 0.1.3

- Moved the account fields and Connect/Disconnect into the **⚙ Settings** panel. The dial pad and connection indicator stay visible when the panel is closed.

## 0.1.2

- Added a green **✓ Connected** indicator that appears after SIP registration succeeds.
- Added a clickable dial pad with `*`, `#`, and a backspace button for entering a destination.

## 0.1.1

- Fixed account registration and dialing over TLS by using the SIP URI format supported by Baresip. TLS server certificate verification remains enabled.
- Added guidance for TLS hostname, port, and certificate errors.

To update from 0.1.0, close CloudCore SIP Client and run the 0.1.1 installer. Windows retains the account settings for the current user.

## 0.1.0

- Configure and register one SIP account using UDP, TCP, or TLS.
- Make and receive G.711 voice calls using Baresip and the default Windows audio devices.
- Optionally remember the SIP password using Windows data protection.

Run `CloudCoreSipClientSetup.exe` on a Windows x64 PC and open **CloudCore SIP Client** from the Start menu. Setup installs the Microsoft .NET Desktop Runtime 10 if a compatible x64 runtime is missing. Keep the app open and registered to receive calls. This version handles one active call at a time.
