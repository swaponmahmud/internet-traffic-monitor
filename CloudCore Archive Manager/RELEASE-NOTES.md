# CloudCore Archive Manager release notes

## 1.2.3

- The File Explorer shortcut menu shows the CloudCore icon on four commands for supported archives. Open the archive, choose extraction options, extract into the current directory, or extract into a folder named after the archive. On Windows 11, use **Show more options**.
- Setup opens the main app directly when you choose to launch it. The **Finish** page offers a separate option to choose default archive apps in Windows.

## 1.2.2

- Updated the app, installer, and archive file icons. File Explorer uses the new archive icon for formats that open with CloudCore by default.

## 1.2.1

- Added a file association window that shows the current Windows handlers for supported archive types and opens the Windows controls for changing them. Setup opens this window at the end of interactive installation.
- Added **Open with CloudCore Archive Manager** to the File Explorer shortcut menu for supported archives.

## 1.2.0

- Added an all-users Setup mode for Windows reference images prepared by an administrator.
- Added a reference-image deployment script that merges archive associations into the Windows baseline. The imported defaults apply to new users at their first sign-in. [Windows image deployment](Deployment/README.md)

## 1.1.0

- A teal 3D archive box with a zipper is used as the app and Setup icon.
- Setup registers the app as an available handler for RAR, ZIP, 7z, ISO, and other supported extensions. Choose the desired defaults in Windows Settings.
- Check for newer CloudCore Archive Manager releases from the Help menu. Setup can enable background checks that show a Windows notification with a link to the release page.

## 1.0.1

- A compact command bar puts New, Open, Extract, Inspect, Add, Verify, and Find above the archive details table.
- Use the Go menu for locations and bookmarks. Open Help → About for publisher and version information.

## 1.0.0

- Browse and filter folders and archive contents, bookmark frequently used locations, inspect archive properties, and extract individual entries or the entire archive.
- Create 7z and ZIP archives with compression controls and AES-256 passwords. Use 7z for solid compression or encrypted filenames. Create split archives and 7z self-extracting archives.
- Update writable archives by adding files, renaming entries, or deleting entries. Test archive integrity, convert archives, and calculate SHA-256 checksums.
- Open and extract RAR and RAR5 with the bundled 7-Zip engine. A separately installed, licensed WinRAR 7.23 or later enables RAR creation, entry editing, repair, recovery records and volumes, comments, and locking.

## Installation and update

Run `Setup.exe` on a supported x64 Windows 10 or Windows 11 PC. Setup installs the app for your Windows account and requests administrator approval when it needs to install the verified Microsoft .NET Desktop Runtime 10. Open **CloudCore Archive Manager** from Start once setup finishes. For a reference image or an update to an all-users installation, use the deployment guide. [Installation instructions](README.md#install) · [Windows image deployment](Deployment/README.md)

## Limitations

- The installer targets x64 PCs. It requires internet access when a compatible runtime is missing.
- RAR repair and volume recovery depend on the state of the archive and the available recovery data. Test repaired files before relying on the results.
- Entry editing supports single-volume 7z, ZIP, TAR, and RAR with the optional WinRAR integration. SFX creation for 7z supports a single output file. RAR SFX creation requires a separately installed WinRAR and leaves the SFX comment empty.
