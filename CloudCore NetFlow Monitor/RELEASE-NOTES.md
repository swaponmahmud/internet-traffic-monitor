# CloudCore NetFlow Monitor 1.2.0 for Windows

Publisher: CloudCoreSoft · [cloudcoresoft.com](https://cloudcoresoft.com/)

**একটি IP-এর আগের গ্রাফ** দেখতে **1h** বেছে নিয়ে তালিকা থেকে IP চাপুন অথবা **Find an exact IP** ঘরে পুরো ঠিকানা লিখুন। এখন থেকে IP শীর্ষ তালিকা থেকে সরে গেলেও প্রতি মিনিটের ডাটা থাকবে। পুরোনো সংস্করণে বাদ পড়া ডাটা আর ফিরে পাওয়া যাবে না।

## What changed

- A separate local IP history keeps received and sent bytes even when an address leaves both top 100 lists. Use the one-hour chart for minute-by-minute values. The 24-hour, seven-day and 30-day charts and CSV use the same history at their respective intervals.
- The chart shows how many uplink minutes are available for the selected IP. Zero indicates no reported traffic during a minute with full address storage. Missing observations stay blank. A never-seen IP shows no samples.
- The collector merges partial minutes across a restart and continues saving the summary if the detailed database becomes unavailable.

## Install or update

1. Check the files against **SHA256SUMS-Windows.txt**. Run **Setup.exe** for the desktop shortcut or use **CloudCoreNetFlow.exe** directly. Both include the native x64 application and SQLite. No separate Microsoft runtime is required.
2. To update, use **Quit → Quit monitor**, back up `%LOCALAPPDATA%\CloudCoreSoft\NetFlowMonitor` after shutdown, and install in the same Windows account. Reopen the desktop shortcut. Existing summaries and the connection profile are retained. Allow a complete minute for new observations. An upgrade can briefly interrupt UDP collection.
3. For a new installation, set the PC address, router export source, UDP port, uplink name and ifIndex under **Connection**. Configure MikroTik IPFIX on a trusted link and restrict the PC firewall to the exporter. See **README.md** for details.

## Limits and verification

- Detailed history uses up to 2 GB, with space reserved for SQLite writes. The separate 512 MiB summary keeps link totals and the top 100 IPs per direction per minute. Both have a 30-day age limit. Older detail expires sooner on busy links. Older charts use any remaining summary records. The period ranking sums retained leader entries.
- The collector tracks up to 100,000 distinct addresses per minute per uplink. The PC and collector must be running. IPFIX arrival times, export delays, packet loss and router bypass can affect readings. These are estimates.
- Verified the x64 installer and executable on Windows 10 Pro build 19045 with the existing 1.1.0 profile and history, and on [Windows 11 Enterprise build 26200](https://github.com/swaponmahmud/internet-traffic-monitor/actions/runs/49337703205) through clean installation, two launches and uninstall under Arm64 x64 emulation. The Windows files have CloudCoreSoft version metadata and are unsigned.
- This update targets Windows. The [RouterOS container and offline wizard](https://github.com/swaponmahmud/internet-traffic-monitor/releases/tag/cloudcore-netflow-monitor-v1.1.0) remain available separately.
