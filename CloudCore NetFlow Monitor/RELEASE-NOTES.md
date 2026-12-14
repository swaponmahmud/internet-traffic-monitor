# CloudCore NetFlow Monitor 1.2.2 for Windows

Publisher: CloudCoreSoft · [cloudcoresoft.com](https://cloudcoresoft.com/)

**ট্রাফিক গ্রাফ** থেকে Data transferred ও সংখ্যার সারি সরানো হয়েছে। নীল রেখা ডাউনলোড আর কমলা রেখা আপলোড দেখায়। নির্দিষ্ট সময়ে কত স্পিড ছিল দেখতে গ্রাফে মাউস নিন বা ট্যাপ করুন।

## What changed

- Uplink and individual IP charts now put the download and upload curves directly below the chart title, with a compact legend.
- The chart has more vertical space on desktop. Hover or tap for the rates at each recorded interval.
- The transfer summary has been removed from the chart. Top IP rankings, search, CSV export, connection settings and history are unchanged.

## Install or update

1. Check the Windows files against **SHA256SUMS-Windows.txt**. Use **Setup.exe** for the desktop shortcut or **CloudCoreNetFlow.exe** for standalone use. The x64 application includes its runtime and SQLite.
2. To update, use **Quit → Quit monitor** and back up `%LOCALAPPDATA%\CloudCoreSoft\NetFlowMonitor` after shutdown. Install in the same Windows account and reopen the desktop shortcut. UDP exports can be missed while the collector is stopped.
3. For a new installation, use **Connection** to specify the IPFIX source, PC address, UDP port, uplink and ifIndex. See **README.md** for RouterOS and firewall guidance.

## Limits and verification

- The one-hour chart uses one-minute observations. Longer ranges group observations together. Missing observations remain gaps. Storage and traffic volume can limit how far back individual IP charts go.
- Tested on Windows 10 Pro and [Windows 11 Enterprise under x64 emulation](https://github.com/swaponmahmud/internet-traffic-monitor/actions/runs/49347269095). The files carry CloudCoreSoft version metadata and are unsigned.
- This release targets Windows. The [RouterOS container and offline wizard](https://github.com/swaponmahmud/internet-traffic-monitor/releases/tag/cloudcore-netflow-monitor-v1.1.0) remain available separately.
