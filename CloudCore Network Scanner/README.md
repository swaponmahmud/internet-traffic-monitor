# CloudCore IP & Port Scanner

CloudCore IP & Port Scanner is a Windows desktop app for checking whether public and private IPv4 devices reply to ping and which TCP ports accept connections. It runs checks from the PC where you open it. The About window shows the publisher, CloudCoreSoft. [Publisher website](https://cloudcoresoft.com/)

## Use the scanner

1. Enter one IPv4 address such as `192.168.1.10`, a CIDR block such as `192.168.1.0/24`, or an inclusive range such as `192.168.1.10-192.168.1.30`. Use the same formats for public IPv4 targets.
2. Select **Scan IPs** to ping each address in the block or range. You can leave the TCP ports field empty.
3. To check TCP ports, enter a list or range such as `22,80,443,8000-8010`. Select **Scan TCP ports** for TCP alone or **Scan IPs and ports** to run both checks.
4. Review the results for ICMP replies, round-trip time, and open TCP ports. The IP scans show how many addresses replied. Select **Cancel** to stop the scan and keep results already shown.

The app accepts unicast IPv4 targets, including public, private, and loopback addresses. Each run supports up to 4,096 addresses and 262,144 TCP checks. A device can appear as **No reply** when a host or network firewall filters ICMP. TCP checks run independently of the ping result, and the list of open ports reflects the selected ports and timeout from this PC.

## Install or update

Run `CloudCoreIPPortScannerSetup.exe` on an x64 PC running Windows 10 or Windows 11. Setup checks the x64 .NET 10 runtime versions and downloads Microsoft .NET Desktop Runtime 10 over HTTPS if required. It checks the downloaded installer against Microsoft's published SHA-512 checksum before running it. Approve the Windows elevation prompt to install, then open **CloudCore IP & Port Scanner** from Start. The same installer upgrades earlier CloudCore Network Scanner versions. Remove the app from **Settings → Apps**.

The app checks GitHub for a newer stable scanner release at startup. Select **Check for updates** to check again. When an update is available, open its GitHub release page from the notification and run the new installer. [GitHub Releases](https://github.com/swaponmahmud/internet-traffic-monitor/releases)

The installer uses a product-specific filename because Windows applies legacy compatibility behavior to executables named `Setup.exe`. [WiX clean-room documentation](https://docs.firegiant.com/wix/development/wips/5184-burn-clean-room/)

## Build and verify

These commands use the .NET 10 SDK and PowerShell. The installer build uses the WiX Toolset. Run from this project directory.

```powershell
dotnet build .\CloudCoreNetworkScanner.csproj -c Release
dotnet run --project .\Smoke\CloudCoreNetworkScanner.Smoke.csproj -c Release
pwsh -NoProfile -File .\Packaging\Build-Setup.ps1
```

The installer defaults to `artifacts\setup\CloudCoreIPPortScannerSetup.exe`. The smoke tests use loopback ping and a temporary loopback TCP listener. To validate the live About view, launch the compiled executable with `--verify-about` and an optional absolute PNG path. Use the setup checks in a disposable x64 Windows 10 guest and a disposable x64 Windows 11 guest, once without .NET Desktop Runtime 10 and once with a compatible x64 runtime already installed. Use a fresh app state for each run.

```powershell
.\Packaging\Test-Setup.ps1 -SetupPath .\CloudCoreIPPortScannerSetup.exe `
  -RuntimeScenario Missing -ResultsDirectory .\qa-missing -DisposableGuest
.\Packaging\Test-Setup.ps1 -SetupPath .\CloudCoreIPPortScannerSetup.exe `
  -RuntimeScenario Installed -ResultsDirectory .\qa-present -DisposableGuest
```

Keep the setup logs, publisher screenshot, and pass result for both runtime scenarios on both Windows versions before publishing. Microsoft documents the current Windows editions and servicing versions supported by .NET 10. [Microsoft .NET installation and Windows support](https://learn.microsoft.com/en-us/dotnet/core/install/windows)

Publish scanner releases with tags in the form `cloudcore-ip-port-scanner-vMAJOR.MINOR.PATCH`, such as `cloudcore-ip-port-scanner-v1.2.0`, and attach `CloudCoreIPPortScannerSetup.exe` to the release. The in-app checker uses both the scanner-specific tag and the installer filename to identify updates in the shared repository.
