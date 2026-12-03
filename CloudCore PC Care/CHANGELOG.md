# Release notes

## 1.4.2

- Setup shows **Download runtime and install** when Microsoft .NET Desktop Runtime 10 (x64) is missing. It offers **Install** when a compatible runtime is already available.
- Setup shows download and installation progress, and provides error details and a log link if installation fails.

Run **CloudCorePcCare-Setup-1.4.2-x64.exe** for a local install or update.

## 1.4.1

- Added a branded cloud-and-check icon to the app, Start menu shortcut, About dialog, and installer.
- Added checks to verify the same icon is present across the packaged Windows artifacts.

Run **CloudCorePcCare-Setup-1.4.1-x64.exe** for a local install or update.

## 1.4.0

- Added **Update all** for verified WinGet offers, alongside **Update selected**.
- Added a visible per-app queue, current download and install stages, and download measurements when available.
- The next app waits for the current installer result. The queue stops before starting another app if Windows needs a restart.

Run **CloudCorePcCare-Setup-1.4.0-x64.exe** for a local install or update.

## 1.3.0

- Added separate administrator review for machine-wide Registry entries blocked by Windows permissions. Values require a fresh scan, selection, confirmation, and backup.
- Added a reason for each skipped Registry value.
- Added in-app updates for selected, verified WinGet software offers, with installer outcomes and an option to stop queued updates. Windows-managed offers remain visible as reports.

Run **CloudCorePcCare-Setup-1.3.0-x64.exe** for a local install or update.

## 1.2.0

- Added **Delete selected** to the Registry review for eligible stale Run and App Paths values.
- Added recoverable per-view backups and restore instructions before deletion.
- Rechecks selected values and their targets before deleting. Entries protected by Windows are skipped.

Run **CloudCorePcCare-Setup-1.2.0-x64.exe** for a local install or update.

## 1.1.0

- Added a single scan that reports all nine checks in Scan Summary, with per-check details and explicit partial or unavailable statuses.
- Added optional cleanup of Windows Recent Items shortcuts and invalid Desktop or Start menu shortcuts, alongside existing junk-file cleanup.
- Added a read-only registry report for selected Run and App Paths references.
- Added Windows Security status, Defender detection history, Windows Update cache checks, and WinGet software offer checks where available.

Run **CloudCorePcCare-Setup-1.1.0-x64.exe** for a local install or in-place update. Registry findings, Windows security checks and update offers are reports.

## 1.0.0

- Added a dashboard for system-drive free space and physical memory use.
- Added preview and confirmation for cleanup of old local temporary files and selected Chrome and Edge caches.
- Added a startup registration list and shortcuts to Windows Startup, Storage, Update, and Security settings.
- Added Windows x64 Setup with Microsoft .NET Desktop Runtime 10 detection and download when needed.

Use **CloudCorePcCare-Setup-1.0.0-x64.exe** to install or update. Close Chrome or Edge before scanning its cache. Startup inventory covers the Windows Run keys and Startup folders, and Windows Settings shows the current status.
