# CloudCore NetFlow Monitor 1.1.0

Publisher: CloudCoreSoft · [cloudcoresoft.com](https://cloudcoresoft.com/)

## New for Windows

**পিসিতে চালাতে** — `Setup.exe` দিয়ে ইনস্টল করুন অথবা সরাসরি `CloudCoreNetFlow.exe` খুলুন। **Connection** থেকে আপনার পিসির IP, রাউটারের IPFIX source IP, UDP পোর্ট, VLAN নাম ও ifIndex দিন। রাউটার থেকে ওই পিসিতে IPFIX পাঠাতে হবে। Windows-এর জন্য Container সেটআপ লাগবে না।

- Use **Setup.exe** for a per-user installation with desktop and Start menu shortcuts. Choose **CloudCoreNetFlow.exe** to run without installation. Verify the download against **SHA256SUMS-Windows.txt**. The x64 application includes its runtime and database engine.
- Launching opens the local dashboard with an automatic browser session. Reopening returns to the running monitor. The connection panel gives target instructions and retries an occupied port or unavailable adapter.
- Use a trusted local link or VPN. Permit UDP only from the router to this PC. Select a routed uplink in RouterOS Traffic Flow and export IPFIX with matching source, destination, port, IP fields, byte counters and interface indexes. Check existing targets before changing anything. No router credentials are requested.
- **Quit** the monitor before updating. Reinstall or replace the portable EXE. The profile and database stay in local AppData. Closing the browser keeps the collector running. A sleeping or stopped PC cannot collect records.
- Windows supports one active uplink. FastTrack, hardware bypass, missing templates, UDP loss and per-minute retention can result in incomplete totals. See README.md for checks, retention, update and rollback steps.

## RouterOS x86-64 container

**রাউটারে চালাতে** — কেবল রাউটারে ডেটা রাখতে চাইলে `Setup-BN.html` ও TAR ইমেজ ব্যবহার করুন। আগে ব্যাকআপ নিন ও রক্ষণাবেক্ষণের সময় নির্ধারণ করুন।

## What's included

- View the top 100 remote addresses on a routed uplink. Rank the latest recorded minute by download or upload speed, or rank a longer period by volume.
- Open an IPv4 or IPv6 address for its chart over 1 hour, 24 hours, 7 days or 30 days. Export chart data as CSV.
- Pin up to 64 addresses and set an optional in-dashboard rate alert. The offline wizard configures one uplink. Manual configurations can use up to eight.

## RouterOS installation

1. Download `Setup-BN.html`, `cloudcore-netflow-amd64.tar`, `SHA256SUMS.txt` and `README.md`. Check the SHA-256 digests before opening the setup page or uploading the image.
2. Back up RouterOS. Confirm the upstream VLAN name and ifIndex, free space, an unused private /30 and a trusted management IPv4. Check existing Traffic Flow settings. If an exporter or target already exists, review the shared exporter instructions in the README.
3. During a maintenance window, enable [Container](https://manual.mikrotik.com/docs/containers/) in device mode and install the matching x86 container package. Schedule physical power access and downtime for activation and reboot.
4. Open the downloaded setup page locally, save its generated password and upload the TAR to RouterOS Files. Apply the installation block, wait for extraction and start the container. Restrict access to the management network. Verify the HTTPS certificate fingerprint in the router log before signing in as `monitor`.
5. Apply the separate IPFIX block after the dashboard opens. Allow several minutes, then check Collector details and compare against uplink counters. Monitor CPU, RAM, disk and packet loss. For updates or rollback, preserve the history mount and follow the README.

## Verification and limits

- The same native x64 installer and application passed installation, two launches, single-instance checks, local session, shutdown and uninstall on Windows 10 Pro build 19045 and [Windows 11 Enterprise build 26200](https://github.com/swaponmahmud/internet-traffic-monitor/actions/runs/49325791911). Windows 11 used Arm64 with x64 emulation. The files have CloudCoreSoft version metadata and are not Authenticode signed.
- Tested with isolated RouterOS 7.23.4 x86-64 CHR instances, a routed VLAN, IPFIX export, persistent history and the browser dashboard. Automated checks include direction, ranking, storage, authentication, branding and three million synthetic IPFIX records.
- No live 1.5 Gbps throughput guarantee. Export delays, CPU bypass, dropped records and ranking limits can affect readings. The graphs use arrival minutes. They are unsuitable for billing.
- Per-minute history retains interface totals, the leading 100 peers per direction and observed pinned addresses. Unpinned histories can have gaps. Retention is up to 30 days within a 512 MiB database budget. Filesystem overhead, the image and SQLite logs require additional free space.
- The optional Linux AMD64 RouterOS container has its own offline setup page. That page creates configuration locally and does not connect to the router.
