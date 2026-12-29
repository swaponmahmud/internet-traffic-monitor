# CloudCore Archive Manager

CloudCore Archive Manager is a Windows desktop app for creating, browsing, testing, and extracting archives. Open **Help → About** to see `Publisher: CloudCoreSoft` and the publisher's website. [CloudCoreSoft](https://cloudcoresoft.com/)

## Install

1. Run `Setup.exe` on an x64 PC running a supported edition of Windows 10 or Windows 11. Setup installs the app for your Windows account.
2. Setup checks for compatible x64 Microsoft .NET Desktop Runtime 10 components. If they are missing, it downloads the Microsoft runtime over HTTPS, verifies its published checksum, and requests administrator approval to install the runtime before continuing. An internet connection is required on this path. If the download or installation fails, follow the setup message and run `Setup.exe` again.
3. On the **Finish** page, select **Open CloudCore Archive Manager** to launch the app or open it later from Start. Use **Settings → Apps** to uninstall it. Run a newer `Setup.exe` over your existing installation to update the app.

Microsoft's supported Windows 10 editions include supported releases in the LTSC and Enterprise channels. [Microsoft's Windows and .NET compatibility table](https://learn.microsoft.com/en-us/dotnet/core/install/windows#supported-versions)

### Choose the default archive app

Setup registers CloudCore Archive Manager for RAR, ZIP, 7z, ISO, and other supported formats. To change Windows defaults during installation, select **Choose default archive apps in Windows** on the **Finish** page. In Windows Settings, choose **CloudCore Archive Manager** for each extension you want it to open. On Windows 10, use **Choose default apps by file type**. You can check or change your choices later from **Help → File associations…**. [Microsoft's Default Apps guidance](https://learn.microsoft.com/en-us/windows/apps/develop/windows-integration/default-apps-platform)

### Preinstall in a Windows image

Use the [Windows image deployment guide](Deployment/README.md) on a fresh reference installation. The guide installs CloudCore for all users and uses DISM to seed archive defaults for each user's first sign-in. The preparation preserves other associations from the reference image's baseline.

## Use the app

| Task | How |
| --- | --- |
| Browse an archive | Select **Open** or drop an archive onto the app. Double-click a folder to open it. Use **Find** to filter the list by name, or select an entry and use **Inspect** to open or preview it. The app previews supported text and common image files up to 8 MiB. |
| Create an archive | Select **New** and choose the source files or folders, format, destination, and compression options. Use 7z for solid compression or encryption of filenames. |
| Extract files | Select **Extract** for the whole archive or right-click items and select **Extract selected…**. Choose the output folder and how to handle existing files. |
| Open a split archive | Keep all parts in one folder, then open the first part, such as `backup.7z.001` or `backup.part01.rar`. |
| Update an archive | In a single-volume 7z, ZIP, or TAR archive, use **Add** to insert files. Right-click items to rename or delete them. A locally installed WinRAR also enables editing single-file RAR archives. |
| Check or convert an archive | Select **Verify** to check archive data. Open **Tools** to see archive information, convert an archive, or calculate a SHA-256 file checksum. |
| Navigate and bookmark | Use **Go** to jump to a folder, open a bookmarked location, or bookmark the current folder. |

The bundled 7-Zip engine supports reading RAR, RAR5, 7z, ZIP, TAR, GZIP, XZ, BZIP2, ISO, CAB, and other formats. You can write 7z, ZIP, TAR, compressed TAR, and single-file GZIP, BZIP2, or XZ. 7z and ZIP support AES-256 encryption. [7-Zip format support](https://www.7-zip.org/)

### File Explorer shortcut menu

Right-click a supported archive to see the commands with the CloudCore icon. In Windows 11, select **Show more options**.

| Command | What it does |
| --- | --- |
| **Open with CloudCore Archive Manager** | Opens the archive in CloudCore. |
| **Extract files with CloudCore…** | Opens the extraction dialog so you can choose a destination and how to handle existing files. |
| **Extract Here with CloudCore** | Extracts into the archive's current folder. |
| **Extract to archive folder with CloudCore** | Extracts into a subfolder named after the archive. |

Right-click a file or folder to add it to a new archive.

File Explorer shows the CloudCore archive icon for each format you assign to CloudCore in Windows Default Apps.

### Optional RAR tools

Install a licensed copy of WinRAR 7.23 or later from RARLAB, then restart CloudCore Archive Manager. With that installation available, choose **RAR** when creating an archive and use **Tools → RAR tools** for repair, recovery records, recovery volumes, comments, and locking. Reading and extracting existing RAR files uses the bundled engine. [WinRAR downloads](https://www.rarlab.com/download.htm)

- For a damaged single-file archive, use **Repair to folder…** and test the resulting copy before relying on it. RAR may produce a partially rebuilt archive when it cannot recover all data.
- For a split archive, place all available RAR and REV parts in one folder. **Reconstruct volumes…** produces a reconstructed set in the output folder. Choose a separate output folder so the recovered files have unique paths.
- A RAR lock prevents accidental changes by the RAR engine. Anyone with access to the file can still delete or replace it. Use a password when you need to protect the contents.
- RAR repair and comment editing apply to single-file `.rar` archives. Leave at least one entry when deleting entries from a RAR archive.

## Updates

Use **Help → Check for updates…** to look for a newer CloudCore Archive Manager release. When you see an available update, open its GitHub release and download `Setup.exe`. For a per-user installation, run the update in that Windows account. For an installation shared by all users, run `Setup.exe /ALLUSERS` from an elevated prompt. [GitHub Releases](https://github.com/swaponmahmud/internet-traffic-monitor/releases)

For a per-user installation, select **Check GitHub for updates in the background** in Setup to receive Windows update notifications. The optional task checks after sign-in and at 12-hour intervals while you are signed in, even when the app is closed. Click the notification to open the release page. Run Setup again and clear the checkbox to turn off background checks.

To receive GitHub release notifications by email or in GitHub, sign in and select **Watch → Custom → Releases** on the repository page. This subscription covers releases for all projects hosted in the repository. [Repository](https://github.com/swaponmahmud/internet-traffic-monitor) · [GitHub notification settings](https://docs.github.com/en/subscriptions-and-notifications/get-started/configuring-notifications)

## Build from source

Build on x64 Windows with the .NET 10 SDK and Inno Setup 7. From this project folder, run `pwsh -File .\Packaging\Build-Setup.ps1` to build `artifacts\setup\Setup.exe`. If needed, pass `-DotNetExe`, `-InnoCompiler`, or `-OutputDirectory` to override the default locations. The build resolves the pinned 7-Zip package from the dependency cache or downloads it from the official release and checks its SHA-256.

For a Release application build without setup, use `dotnet build .\CloudCoreArchiveManager.csproj -c Release`, then run `Packaging\Get-ArchiveEngine.ps1` with `-Destination` set to the build's `Tools\7-Zip` directory.

After release verification, publish the application's GitHub Release with a tag such as `cloudcore-archive-manager-v1.2.3` and attach that version's `Setup.exe`. The updater uses the project-specific tag to identify this app in the shared repository.

## Third-party software

CloudCore Archive Manager uses the 7-Zip command-line executable and modules for archive operations. 7-Zip includes code licensed under the GNU LGPL and BSD 3-Clause terms, plus components subject to the unRAR restriction. The installation includes 7-Zip's notices and corresponding source archive. [7-Zip project and source downloads](https://www.7-zip.org/download.html)
