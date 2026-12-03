# CloudCore PC Care

CloudCore PC Care is a Windows desktop maintenance app by CloudCoreSoft. Use it to check free space and physical memory, review files eligible for cleanup, and manage startup through Windows Settings.

## Install

1. Get **CloudCorePcCare-Setup-1.4.2-x64.exe** from the local build output in `artifacts\cloudcore-pc-care\installer` or the GitHub Release once published. The app targets Windows 10 and Windows 11 on x64 PCs.
2. Open Setup. Choose **Download runtime and install** if Microsoft .NET Desktop Runtime 10 (x64) is missing, or **Install** if a compatible runtime is ready. Approve the administrator prompt. Setup fetches the missing runtime from Microsoft over HTTPS, verifies its published SHA-512 hash, and installs it before CloudCore PC Care.
3. Open **CloudCore PC Care** from the Start menu. **About** is at the bottom of the left sidebar.

Run the new version's installer to update. If the runtime download fails, check the internet connection, review the Setup log, and run Setup again. If you opened the app directly and Windows reports a missing runtime, use Setup or install the [.NET Desktop Runtime 10 Windows x64 installer](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) from Microsoft. To uninstall, find **CloudCore PC Care** in the Windows installed apps list. The Microsoft runtime can stay installed for other applications.

## Use

- **Overview** reports the system drive's free space and physical memory when the app starts, when you return to Overview, and after each scan or cleanup.
- **Scan PC** runs nine checks and displays their results and coverage in **Scan Summary**. Select **Details** next to a result to see what was checked.
- **Privacy traces** checks the current user's Windows Recent Items shortcuts. Clearing those shortcuts preserves the original files and browser history.
- **Junk files** checks the current user's Temp folder (48 hours and older) and disk and code caches in standard Chrome and Edge profiles (24 hours and older). Close browser windows and background processes to check the corresponding cache.
- **Invalid shortcuts** finds `.lnk` files on the Desktop and in the Start menu with confidently missing targets on fixed local drives. Cleanup removes the selected shortcut only.
- **Registry entries** reports potentially stale local executable references from Run and App Paths keys. Open **Review**, choose specific values, and confirm **Delete selected**. Skipped values show a reason, such as denied permission, changed data, or a target that is no longer confirmed missing. Use **Review as administrator** when Windows denies access to a machine-wide value. After you approve Windows' UAC prompt, a separate window scans machine-wide Registry values and asks you to choose and confirm the values there. App Paths cleanup removes only the default value, preserving the key and its other values. Every deletion has a backup.
- **Antivirus protection** and **Firewall** read Windows Security Center, with details for active firewall profiles. **Spyware threats** reports active Microsoft Defender detections or recent historical events when active records are unavailable. To start a malware scan, open Windows Security from the result.
- **Outdated drivers** checks the Windows Update cache. In **Outdated software → Review**, use **Update all** for every verified WinGet offer in the list, or tick specific apps and select **Update selected**. The next app waits for WinGet to return the current installer result. Each row shows its queue status. The active app shows download, verification, or installation as WinGet reports those stages. A download percentage appears when WinGet supplies one, otherwise the progress indicator shows continuing activity. Vendor installers may ask for approval. **Stop after current** cancels queued updates. A required restart pauses the queue. Windows-managed updates and offers with incomplete package information appear as reports. WinGet can contact Microsoft to check catalog data and download installers.
- **Review files** shows category, full path, size, and modification time. Check the desired cleanup rows, use **Clean selected** to review sources, and confirm to permanently remove the chosen files. The app skips files that are inaccessible, open, changed, linked, or outside its eligible locations.
- **Startup apps** shows registrations from the Windows Run keys and Startup folders. **Open Startup settings** lets you check current status and change it using Windows.
- **Windows tools** opens the built-in Storage, Windows Update, and Windows Security settings pages.

If a scan stops at its file limit, run another scan after cleaning to check for more. Scan results and startup information stay on the PC.

### Restore a Registry cleanup

Use **Open backup folder** after a cleanup, or find its dated folder under `%LOCALAPPDATA%\CloudCoreSoft\CloudCore PC Care\Registry backups` in the account that performed the cleanup. Read `Restore.txt` before importing. The backup is grouped by Windows Registry view so the entries can be restored to the same view. Review the recorded values first, because importing a backup can overwrite values an application has since recreated.

## Build and verify

From the repository root, use PowerShell with .NET SDK 10 installed:

```powershell
& '.\CloudCore PC Care\Build.ps1'
dotnet run --project '.\CloudCore PC Care\Smoke\CloudCorePcCare.Smoke.csproj' -c Release
```

Use the repository's `.sdk\dotnet.exe` if the SDK is installed there. The build uses WiX Burn to produce `artifacts\cloudcore-pc-care\installer\CloudCorePcCare-Setup-1.4.2-x64.exe` and verifies publisher metadata in the executable, bundle, and MSI. The smoke test covers isolated cleanup fixtures, the software update queue and progress, the window icons, and the rendered About publisher. [Verify-Branding.ps1](Packaging/Verify-Branding.ps1) checks packaged icons. [Verify-RuntimeSetup.ps1](Packaging/Verify-RuntimeSetup.ps1) checks the runtime condition, button labels, and Microsoft download pin before the Windows installation tests.

Keep the installer filename as built. Windows applies compatibility shims to the literal name `Setup.exe` that load additional DLLs, and [WiX rejects that bundle filename](https://www.firegiant.com/blog/2016/1/20/wix-v3102-released/). CloudCore PC Care uses the versioned installer name with the project owner's approval.

The installer embeds unmodified components from [WiX Toolset 6.0.2](https://github.com/wixtoolset/wix/tree/v6.0.2), distributed under the [Microsoft Reciprocal License](https://github.com/wixtoolset/wix/blob/v6.0.2/LICENSE.TXT). The app host is provided by [.NET](https://github.com/dotnet/runtime) under the [MIT license](../Installer/ThirdPartyNotices/DotNet-LICENSE.txt). See the [third-party .NET notices](../Installer/ThirdPartyNotices/DotNet-THIRD-PARTY-NOTICES.txt). The Desktop Runtime installer is downloaded directly from Microsoft when needed.

Before public release, run [Test-Setup.ps1](Packaging/Test-Setup.ps1) against the final distributable on disposable Windows 10 and Windows 11 x64 guests in both `Missing` and `Installed` runtime scenarios. Use a fresh guest or snapshot for each case. The guest needs access to Microsoft's HTTPS download in the `Missing` scenario. Open Setup interactively on the matching guest to verify that **Download runtime and install** and **Install** are displayed in the correct cases. The script records the Windows build, installer branch, installed executable metadata, Start menu shortcut, and About result. Use the matching version tag, for example `cloudcore-pc-care-v1.4.2`.

## Icon artwork

The [PNG](Assets/CloudCorePcCare.png) and [multi-size Windows icon](Assets/CloudCorePcCare.ico) use the same artwork generated with the built-in ImageGen tool. The repository's `Installer\Export-Icons.ps1` prepares the Windows icon frames and the in-app PNG.

> Use case: logo-brand. Create one original Windows desktop app icon for CloudCore PC Care. A bold ivory cloud outline enclosing a mint-teal checkmark, centered on an opaque deep-navy rounded-square tile with a subtle dark-teal inner gradient. Single clean silhouette, precise edges, strong contrast and thick strokes legible at 16 pixels. Square canvas, tile uses about 90 percent of canvas; genuinely transparent outside its rounded corners. Flat front-on view. No words, letters, extra badges, borders, floor, external shadows, mockup, or watermarks.
