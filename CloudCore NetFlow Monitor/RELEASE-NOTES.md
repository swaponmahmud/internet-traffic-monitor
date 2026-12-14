# CloudCore NetFlow Monitor 1.2.1 for Windows

Publisher: CloudCoreSoft · [cloudcoresoft.com](https://cloudcoresoft.com/)

**গ্রাফের আপডেট** — মোট ট্রাফিক ও আলাদা IP-এর গ্রাফে ডাউনলোড আর আপলোডের বাঁক এখন মসৃণ। কোনো সময়ের আসল মান দেখতে গ্রাফে মাউস নিন বা ট্যাপ করুন। ডাটা না থাকলে ওই অংশ ফাঁকা থাকবে।

## What changed

- Both the uplink and individual IP charts now use smooth curves. Each curve passes through the recorded values, preserves peaks and stays between adjacent measurements.
- Hover or tap to highlight download and upload values at the selected time. Missing intervals remain blank.
- This update changes only chart rendering. Existing history, rankings, rates, CSV output and MikroTik settings stay the same.

## Install or update

1. Check the Windows downloads against **SHA256SUMS-Windows.txt**. **Setup.exe** installs the app and creates a desktop shortcut. **CloudCoreNetFlow.exe** is the standalone alternative. Both contain the native x64 application and SQLite.
2. For an upgrade, choose **Quit → Quit monitor**, back up `%LOCALAPPDATA%\CloudCoreSoft\NetFlowMonitor` after shutdown and run the installer in the same Windows account. Reopen the desktop shortcut to start a new local browser session. UDP exports can be missed while the collector is stopped.
3. For a first installation, configure the IPFIX source, PC address, port, uplink and ifIndex under **Connection**. See **README.md** for RouterOS setup and firewall guidance.

## Limits and verification

- Curves illustrate the space between measured intervals. The one-hour chart uses one-minute observations. Longer ranges aggregate intervals. The separate 2 GB detailed history and 512 MiB summary retain up to 30 days, subject to space and the existing address limits.
- The x64 installer was tested on Windows 10 Pro and [Windows 11 Enterprise using x64 emulation](https://github.com/swaponmahmud/internet-traffic-monitor/actions/runs/49341418243). The Windows files carry CloudCoreSoft version metadata and are unsigned.
- This release targets Windows. The [RouterOS container and setup wizard](https://github.com/swaponmahmud/internet-traffic-monitor/releases/tag/cloudcore-netflow-monitor-v1.1.0) remain available separately.
