# CloudCore IP & Port Scanner release notes

## 1.2.0

- Renamed the app to **CloudCore IP & Port Scanner** and added its icon to the window, executable, Start menu, and installer.
- The app checks GitHub at startup and shows a notification when a newer stable scanner release is available. Select **Check for updates** to check on demand.
- Run `CloudCoreIPPortScannerSetup.exe` to install or upgrade. Future updates use the `cloudcore-ip-port-scanner-vMAJOR.MINOR.PATCH` GitHub release tags.

## 1.1.1

- **Scan IPs** pings each address and works with an empty TCP ports field. Use **Scan TCP ports** or **Scan IPs and ports** when checking open ports.
- Scans that include ping show the number of addresses that replied, alongside the per-address results and round-trip times.

## 1.1.0

- Scan public and private unicast IPv4 targets, including single addresses, CIDR blocks such as `/24`, and inclusive ranges. Loopback addresses are supported.
- Each run supports up to 4,096 addresses and 262,144 TCP checks.

## 1.0.0

- Scan a private IPv4 address, CIDR block, or inclusive address range.
- Run ICMP ping and TCP port checks independently or together. See ping response time and which selected ports accepted connections.
- Set a probe timeout and cancel an active scan while keeping completed results on screen.
- Install with the x64 Windows setup executable. The installer adds Microsoft .NET Desktop Runtime 10 when needed.

This version supports private IPv4 and IPv4 loopback addresses. The port scan covers TCP. For installation, updates, and scan examples, see the [README](README.md).
