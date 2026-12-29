# CloudCore Internet Meter

CloudCore Internet Meter is a light-themed Windows network monitor from CloudCoreSoft. It shows which applications are connected, which ports and remote IPs they use, and how much data the PC transfers. You can block individual executables through Windows Firewall and filter website domains through Windows DNS.

**Current release** · **v1.1.6** · **Windows x64**

[Download Setup.exe or the Offline MSI](https://github.com/swaponmahmud/internet-traffic-monitor/releases/tag/v1.1.6)

![Applications and endpoint details in the CloudCore Internet Meter dashboard](../docs/screenshots/applications.png)

The dashboard uses a light glass theme with larger speed cards and solid backgrounds for data tables. On Windows 11 build 22621 and later, Windows draws the Mica backdrop and Acrylic dropdowns when transparency is available. The same layout uses light fills on earlier Windows builds.

## Applications and ports

- The **Applications** tab groups local TCP ports, local UDP ports, remote TCP ports, and TCP peer counts by executable.
- Select an application to see its executable path and endpoint details. The lower table shows PID, protocol, local and remote IP addresses, local and remote ports, and TCP state where available. Local UDP bindings are shown even when Windows reports no fixed remote endpoint.
- Search by application name, path, or process ID. Use **Non-loopback TCP** to focus on TCP connections beyond the local loopback interface or **Managed firewall rules** to find executables with rules even when they have no current connections.
- **Live connections** refreshes the list about every two seconds. You can pause the list or use **Refresh** to update it manually. Speed and IP traffic sampling continue while the application list is paused.

## Live bandwidth and taskbar meter

- The dashboard shows separate download, upload, and combined rates. With capture active, the dashboard uses public IP traffic for its internet estimate. It uses adapter counters as a fallback. Adapter counters can include LAN traffic.
- The dashboard and taskbar meter use the same rate formatter. The live figures switch between kbps, Mbps, and Gbps. They use decimal network units with 1 Gbps equal to 1,000 Mbps.
- Both GitHub installers include the compact light meter inside the primary Windows taskbar. On Windows 11 it uses an app-owned window positioned in a free part of the taskbar, preferring the space immediately before the notification area. The meter moves when Explorer rearranges its buttons and hides when the taskbar is hidden or covered.
- Click the meter or the Windows notification area icon to open the dashboard. Minimizing or closing the main window keeps monitoring in the notification area. Its menu can hide the meter or exit the application.
- The separate Microsoft Store build uses the notification area icon and tooltip for its speed display.

## IP traffic

The **IP Traffic** tab groups captured TCP and UDP traffic by remote IPv4 or IPv6 address. Each row shows public or local scope, the current download and upload rates in Mbps, and bytes received and sent since capture started. Search by IP or switch among **All IPs**, **Public IPs**, and **Local / other IPs**.

The installed Windows service collects the traffic using Event Tracing for Windows (ETW). Per-IP totals start over when capture restarts. VPNs and proxies can affect which remote address Windows reports. When using the app without the installed service, **Enable IP traffic** can start capture with administrator approval.

[IP Traffic screenshot](../docs/screenshots/ip-traffic.png)

## Application bandwidth and history

Open **App Usage** to see each executable's live download and upload speed alongside today's usage, this month's usage, lifetime totals, and totals for selected dates. Search by executable name or path. The Windows service records new usage continuously, including while the dashboard is closed. Totals reflect public IPv4/IPv6 traffic that Windows can attribute to a process. Shared services and VPNs can aggregate traffic under one executable.

Select an executable and enter an upload cap in Mbps to create a persistent Windows QoS policy. **Remove cap** removes that application's policy. The cap applies to outbound traffic and needs Windows support for local QoS policy changes. [Windows QoS policy](https://learn.microsoft.com/en-us/windows-server/networking/technologies/qos/qos-policy-top)

[App Usage screenshot](../docs/screenshots/application-usage.png)

## Usage history

**Usage History** tracks total PC adapter usage from the first saved sample. Every period shows the date range, download, upload, and combined data volume.

| Period | Date range |
| --- | --- |
| Today | Current local date |
| Yesterday | Previous local date |
| Last week | Previous calendar week, Monday through Sunday |
| This month | First day of the current month through today |
| Last month | Previous calendar month |
| This year | January 1 through today |
| Lifetime | All recorded usage |

The app stores this history locally in `%LOCALAPPDATA%\CloudCoreSoft\Internet Traffic Monitor\usage.db`. The history uses monitored adapter counters and can include LAN traffic. It keeps updating while the app runs in the tray. On the same boot, the app can recover some usage after reopening if the adapter counters are intact. A reboot or adapter counter reset starts a fresh baseline, so gaps can occur when the app is fully exited. Existing history from earlier app versions is migrated when available.

[Usage History screenshot](../docs/screenshots/usage-history.png)

## Network tools

- **Data limit** uses PC adapter totals and compares them with a monthly GB limit. Set the first day of the billing cycle from 1 to 31. Short months use their last day when the chosen day is unavailable. The app can show 80% and 100% threshold notifications while running, including in the tray. A zero limit disables alerts.
- **App alerts** optionally reports the first public traffic from a newly observed executable. The view shows its path, remote IP, and first observation time. Select an alert to open the Windows Firewall block confirmation for that executable.
- **CSV reports** exports daily PC totals, per-application byte totals, or the Adult Filter block list for selected dates. Block exports use each saved domain's most recent block time. The CSV includes raw bytes and opens in spreadsheet software.
- **Diagnostics** tests the Windows DNS lookup for `example.com` and sends four ICMP requests to the active default gateway. It shows the lookup time, gateway latency, and ICMP packet loss.

## Application firewall controls

Use **Block** or **Unblock** in the **Outbound rule** column. Blocking creates a Windows Firewall rule for that executable across Windows network profiles, including LAN connections. Windows requests administrator approval for changes. **Unblock** removes the matching rule created by CloudCore Internet Meter. Managed or disabled firewall policies can restrict what the app can change.

## Website blocking

Under **Website Blocking → Rules**, enter a domain or website URL. **Block website** creates a DNS rule for the domain. Enable **Include subdomains** to apply the rule below that name. **Allow website** creates an exception. The most specific matching rule takes precedence, so you can block `example.com` and still allow `docs.example.com`.

Website filtering applies to requests that use the app's Windows DNS resolver. Browsers with their own Secure DNS, some VPNs and proxies, cached DNS results, and connections made directly to IP addresses can bypass this path. Rules apply to domain names. The app requires administrator approval before changing Windows DNS settings.

[Website Blocking screenshot](../docs/screenshots/website-blocking.png)

### Adult Filter

The **Adult Filter** toggle sits in the upper-left corner of the dashboard. **ON** is green and **OFF** is red. When enabled, the app forwards applicable DNS requests to Cloudflare Families, which filters known adult and malware domains. Allow rules and local names can continue to use the previous resolver. [Cloudflare Families documentation](https://developers.cloudflare.com/1.1.1.1/ip-addresses/)

Turning **Adult Filter OFF** restores the saved IPv4 and IPv6 DNS configuration, clears the Windows DNS cache, and pauses manual block rules. Use **Resume manual blocks** in **Rules** to run manual rules on their own. Use **Restore original DNS** when that option appears. **Reset filters** removes the rules and history. Full uninstall also restores the saved DNS configuration.

Open **Website Blocking → Schedule** to select days and start and end times. The Windows service applies those hours in the PC's local time and supports schedules that cross midnight. Disable the schedule to resume manual control of the dashboard toggle.

### Blocked domains and DNS activity

Select **Adult Filter blocks** beside the toggle to see domains blocked by Cloudflare Families. The list shows the most recent block time and the number of blocked DNS requests per domain. The latest 500 blocked domains are saved on the PC and remain available when filtering is off and after the service restarts. The Windows account that approved activation can read the list in the app. If you upgraded while Adult Filter was already on, turn it off and back on once to approve saving new blocks.
Use the domain search and date fields to narrow the list by most recent block time.

**Website Blocking → Activity** shows up to 500 recent DNS entries grouped by domain and result, including the latest request time and count. **Blocked only** narrows that view to Adult Filter and manual blocks. This general activity list stays in service memory and restarts with a new activation session or a service restart. The logs contain domain names and DNS outcomes. Individual web page URLs and contents are outside their scope.

![Dedicated Adult Filter block list with the toggle in the upper-left](../docs/screenshots/adult-filter-blocks.png)

[Website Activity screenshot](../docs/screenshots/website-activity.png)

## Install or update

Choose either installer from the [v1.1.6 release](https://github.com/swaponmahmud/internet-traffic-monitor/releases/tag/v1.1.6).

- **Online Setup** (`CloudCoreInternetMeter-Setup-1.1.6-x64.exe`) checks for Microsoft .NET Desktop Runtime 10.0.15 or a newer 10.0 patch for x64. If required, choose **Download & Install**. Setup downloads about 60 MB from Microsoft, verifies the download, installs the runtime, then installs the app and service.
- **Offline MSI** (`CloudCoreInternetMeter-Offline-1.1.6-x64.msi`) includes the runtime files and works without an internet connection.

Exit any running copy from the notification area before updating. Open the installer and approve the Windows administrator prompt. The installer upgrades Internet Traffic Monitor in place and keeps existing usage data and filtering settings. Use the installer's Open app option or launch CloudCore Internet Meter from Start.

Both installers use `C:\Program Files\CloudCoreSoft\CloudCore Internet Meter` by default. They install the **CloudCore Internet Meter Capture** service, which starts during installation and with Windows. The dashboard runs under your normal Windows account and reads capture data locally. The GitHub installers are unsigned. Uninstall from **Settings → Apps → Installed apps**. Local usage history remains available for a subsequent installation.

The desktop app starts in the notification area when you sign in to Windows. Click the tray icon, the taskbar meter, or the Start menu shortcut to open the dashboard. To change automatic startup for your account, open **Settings → Apps → Startup**.

Open **About → Check for Updates** to look for a newer Internet Meter release. If one is available, **Download update** opens the GitHub installer download in your browser. The app also checks in the background after Windows sign-in and shows a notification when an update is available.

### What stays on the PC

Usage totals are kept in the local SQLite database. Live endpoint and per-IP traffic data are read locally from Windows. The capture service keeps general DNS activity in memory and saves the dedicated block list in a protected Windows registry key. When Adult Filter is enabled, the chosen DNS provider receives the DNS requests it handles.

## Source and builds

| Project | Purpose |
| --- | --- |
| [InternetTrafficMonitor](.) | C# and WPF dashboard, taskbar meter, and notification area controls |
| [InternetTrafficMonitor.Core](../InternetTrafficMonitor.Core) | Endpoint snapshots, Windows Firewall integration, ETW capture, DNS policy, and SQLite usage history |
| [InternetTrafficMonitor.Service](../InternetTrafficMonitor.Service) | Automatic Windows service, loopback DNS resolver, and local named pipe reports |
| [InternetTrafficMonitor.Smoke](../InternetTrafficMonitor.Smoke) | Checks for endpoint capture, usage history, DNS activity, service communication, and WPF |
| [Installer](../Installer) | WiX MSI setup and the separate Microsoft Store packaging workflow |

Build both public installers on Windows with the .NET 10 SDK. The installer projects restore WiX 6. The finished EXE and MSI are written to `artifacts\setup`.

~~~powershell
powershell -ExecutionPolicy Bypass -File .\Installer\Build-Installers.ps1
~~~

Run the smoke checks after building.

~~~powershell
dotnet build .\InternetTrafficMonitor.Smoke\InternetTrafficMonitor.Smoke.csproj -c Release -m:1
.\InternetTrafficMonitor.Smoke\bin\Release\net10.0-windows\InternetTrafficMonitor.Smoke.exe
~~~

To build the unsigned Store variant, publish the self-contained service and the Store desktop payload.

~~~powershell
dotnet publish .\InternetTrafficMonitor.Service\InternetTrafficMonitor.Service.csproj -c Release -r win-x64 --self-contained true -p:RuntimeFrameworkVersion=10.0.15 --artifacts-path .\artifacts\release-1.1.6\store-build -o .\artifacts\release-1.1.6\service
dotnet publish .\InternetTrafficMonitor\InternetTrafficMonitor.csproj -c Release -r win-x64 --self-contained true -p:RuntimeFrameworkVersion=10.0.15 -p:StoreRelease=true --artifacts-path .\artifacts\release-1.1.6\store-build -o .\artifacts\release-1.1.6\store-app
dotnet build .\Installer\InternetTrafficMonitor.Installer.wixproj -c Release -p:StoreRelease=true -o .\artifacts\store-unsigned
~~~

See the included [third-party notices](../Installer/ThirdPartyNotices) for runtime and library attributions.

## Developer

The **About** tab shows **Publisher: CloudCoreSoft** and links to the publisher website. [CloudCoreSoft](https://cloudcoresoft.com/)
