# CloudCore NetFlow Monitor

Version 1.0.0 · Publisher: CloudCoreSoft · [cloudcoresoft.com](https://cloudcoresoft.com/)

Run the IPFIX collector, SQLite database and HTTPS dashboard on a MikroTik RouterOS x86-64 router. No PC needs to stay online. This release targets RouterOS 7.23.4 and has been exercised on x86-64 CHR with a routed VLAN. Check the **actual upstream VLAN name and ifIndex** on your router.

## বাংলা নির্দেশনা

রিলিজ থেকে `Setup-BN.html`, `cloudcore-netflow-amd64.tar` ও `SHA256SUMS.txt` নিন। সেটআপ পেজটি ডাউনলোড করে ব্রাউজারে খুলুন। এটি অফলাইনে চলবে। পাসওয়ার্ডটি তৈরি হওয়ার পর নিরাপদে রাখুন। শুধুমাত্র TAR ফাইলটি রাউটারের Files-এ আপলোড করলেই হবে। পেজের দুটি কমান্ড ব্লক আলাদাভাবে চালান।

রাউটারের ইন্টারনেটমুখী VLAN-এ যে বাইরের IP থেকে ডেটা আসছে সেটি Download (RX)। যে বাইরের IP-তে ডেটা যাচ্ছে সেটি Upload (TX)। **Latest minute** থেকে সর্বশেষ রেকর্ড হওয়া মিনিটের গতি দেখুন। **Period total** থেকে নির্বাচিত সময়ের মোট ডেটা দেখুন। তালিকায় Download বা Upload চাপলে সেই কলাম অনুযায়ী সাজাবে। কোনো IP-তে ক্লিক করলে সেই IP-এর গ্রাফ দেখাবে। গ্রাফের সময় আপনার ব্রাউজারের সময়। ফাঁকা অংশ মানে ওই সময়ে কোনো রেকর্ড সংরক্ষিত নেই।

**চলমান নেটওয়ার্কে আগে ব্যাকআপ ও রক্ষণাবেক্ষণের সময় নিশ্চিত করুন।** Container মোড চালু করতে x86-এ পাওয়ার সাইকেল এবং প্যাকেজ ইনস্টল করতে আলাদা রিবুট লাগতে পারে। আগে থেকেই Traffic Flow চালু থাকলে সরাসরি নতুন সেটআপ দেবেন না। কোনো ডিস্ক ফরম্যাট করবেন না।

## Before installing

1. Save the current configuration, including Traffic Flow targets and timing. Arrange a maintenance window and local console access. Review [MikroTik's container guidance](https://manual.mikrotik.com/docs/containers/) before enabling third-party code on an edge router.
2. Check the device, package, disk space and exporter state with the read-only commands below. Confirm that the VLAN is a routed internet uplink. A PPPoE or tunnel sitting on a VLAN may require observing its logical interface instead. The wizard supports routed VLANs.

```routeros
/system/resource/print
/system/device-mode/print
/system/package/print where name="container"
/interface/vlan/print
/interface/print oid where name="INT"
/ip/traffic-flow/print
/ip/traffic-flow/target/print
/ip/traffic-flow/ipfix/print
```

3. Replace `INT` with the exact name. The last component of the `name=` OID is the interface index. For example, `.1.3.6.1.2.1.2.2.1.2.4` means 4. The displayed row number and VLAN tag are unrelated. Check the index again after changing interfaces, upgrades or reboots.
4. If device mode shows `container: no`, run `/system/device-mode/update container=yes` only during the window. On x86 confirm by physically power cycling within the displayed countdown. A normal reboot cancels this confirmation. Verify that the flag is yes after startup.
5. An XA package is available for download and still uninstalled. Get the **same version** x86 container NPK from [MikroTik's archive](https://mikrotik.com/download/archive). Upload only that package to the root of Files, then restart RouterOS normally during the window. Confirm that the installed package version matches RouterOS.
6. Keep storage and RAM headroom for the router. The wizard uses a 512 MiB database budget, a 512 MiB container memory limit, a 320 MiB Go soft memory target and two Go execution threads. Database logs, the image, filesystem metadata and temporary writes need extra space. Use persistent storage with adequate endurance. Check remaining space regularly, especially on small system volumes.
7. Verify both downloads before use. Compare SHA-256 values against the published SHA256SUMS.txt. In PowerShell, use `Get-FileHash .\Setup-BN.html, .\cloudcore-netflow-amd64.tar`. On Linux use `sha256sum Setup-BN.html cloudcore-netflow-amd64.tar`.

## Fresh installation

- Open the downloaded **Setup-BN.html** in a browser. It runs locally and generates the RouterOS commands, a random 160-bit dashboard password and a SHA-256 verifier. Save the password in a password manager. Do not enter your router login. Treat generated commands as private. Generating a second time creates a different password.
- Choose an unused private /30. Check the entire routing table and any overlapping LAN, VPN or management routes first. The first host becomes the router gateway and the second becomes the container. Select one trusted administrator IPv4 address as seen by the container. Access is limited to that address, plus HTTP Basic authentication over TLS.
- Review your forwarding policy. Allow only the trusted management host to reach container TCP 8443 through the management network or VPN. Restrict UDP 2055 to router-originated exports, prevent subscriber source spoofing and block unnecessary traffic from the container. Do not expose either port to the WAN. The wizard leaves firewall rules, routes outside the connected /30, NAT and FastTrack unchanged. With a default-deny firewall you may need a narrow management allow rule.
- Upload the verified TAR to the root of Files without renaming it. Paste block 4 in New Terminal, or upload its generated cc-install.rsc and run `/import file-name=cc-install.rsc`. This creates a veth, address, mount, configuration and container. It needs an unused cc-root and cc-history. No Docker registry or host Docker installation is required.
- Wait for extraction to finish. With the container stopped (S), start it and check the log.

```routeros
/container/start [find where name="cc-flow"]
/container/print
/log/print where message~"certificate SHA256"
```

- Visit the generated HTTPS URL, for example `https://172.31.255.2:8443/`. Compare the browser's certificate SHA-256 fingerprint with the current router log over a trusted connection **before entering credentials**. The username is `monitor`. A private ECDSA certificate and key are generated on first launch in /data. A trusted certificate and matching unencrypted key may be supplied as server.crt and server.key before launch. Protect this directory. Replace a generated certificate before expiry (two years) or after changing the host IP.
- When the dashboard opens, run block 5 or import cc-enable.rsc. The fresh exporter uses IPFIX v10, UDP 2055, a 60-second active timeout, 15-second inactive timeout and one-minute template timeout. The commands stop on existing targets or sampling. Check any errors before retrying. RouterOS imports are not transactional.
- Wait for templates, exports, and a completed minute. Use **Collector details** to check missing templates, rejected sources, unsupported data and skipped writes. Check `/ip/traffic-flow/monitor duration=5s` and `/interface/monitor-traffic <uplink> once`. Compare several minutes under typical traffic. Watch CPU, free memory, storage and unmanaged packets. A 1.5 Gbps link can have widely varying packets and flows per second. This release carries no line-rate guarantee.

## Existing exporter and multiple uplinks

Both wizard blocks stop if an exporter is enabled or any targets already exist. Preserve the existing configuration. Review its interface selection, IPFIX fields, sampling, timing and target capacity with the operator. A shared exporter needs a custom installation. Provision the container separately using the settings below. After verifying compatibility, add a dedicated IPFIX target with the veth gateway as src-address and the container IP as dst-address. The template needs source/destination addresses, bytes, ingress and egress interface indexes. Use unsampled export. Sampled bytes are not scaled. The monitoring interface and the exported input/output indexes must agree.

For multiple uplinks, set the cc-config environment value `FLOW_INTERFACES` to e.g. `INT=4,BDIX=8,GGC=11`, include the relevant interfaces in Traffic Flow and restart the container. Use unique labels and indexes. A flow crossing two selected uplinks is measured at both interfaces. Never combine those interface totals for billing. For one interface the wizard generates the whole setup. The program uses no RouterOS API credentials.

| Environment | Purpose |
|---|---|
| FLOW_HOST / FLOW_EXPORTER | Container IP for TLS and the only accepted IPFIX sender |
| FLOW_ADMIN_CIDR | Allowed dashboard source, set to one /32 by the wizard |
| FLOW_AUTH_HASH | SHA-256 hex digest of a randomly generated dashboard password |
| FLOW_INTERFACES | One to eight label=ifIndex pairs |
| FLOW_PIN | Up to 64 comma-separated remote IPs to keep whenever observed |
| FLOW_ALERT_MBPS | Dashboard alert for either direction in the latest recorded minute, 0 disables |
| FLOW_TOP | Per-direction per-minute retention, 100 by default, maximum 1000 |
| FLOW_DAYS / FLOW_DISK_MIB | Default 30 days and 512 MiB. Space pressure can shorten history |
| FLOW_DATA | Persistent mount inside the container, default /data |

## Reading the charts

IPFIX on the upstream VLAN uses the source of inbound flows and destination of outbound flows. Local clients are not the ranking key. IPv4 and IPv6 unicast peers are supported. Ordinary exports can also include the router's own traffic. CPU-bypassed traffic, lost UDP exports and missing templates can produce gaps or undercounts. See [MikroTik Traffic Flow](https://manual.mikrotik.com/docs/diagnostics-monitoring-and-troubleshooting/traffic-flow/).

- Each point uses received flow bytes assigned to the **minute of receipt**. A timeout may move traffic into a later minute. These rates are estimates, not packet-level peaks. There is no payload capture or continuous Torch.
- **Latest minute** ranks remote IPs by average bit rate during the last saved minute and shows its timestamp. **Period total** ranks them by saved bytes in the selected range. Sort either direction by clicking Download or Upload. The graph and summary always follow the time range and the IP you select.
- The latest completed minute becomes available after the next write. Views group by 1 minute, 5 minutes, 1 hour and 4 hours. Average speeds divide by recorded minutes only. CSV contains UTC bucket starts, recorded minutes and exact received byte counters. Display units use decimal bits and bytes.
- Per minute, each interface retains all matched byte totals plus the union of the leading 100 addresses in each direction and any observed pins. Ranking over longer periods sums these retained records. An IP outside both rankings can have partial totals. Pin peers before monitoring if you need all their observed minutes. Missing records are gaps. Top 100 sorts by recorded volume.
- The in-memory minute tracks up to 100,000 distinct peers per link plus pins. The report ranking considers up to 250,000 distinct retained peers starting with the newest minute. The UI flags truncation. Exact address queries still search all saved samples. Alerts are in-page only.
- SQLite stores packed minute records and expires old data. At 90% of the configured budget it begins removing the oldest six-hour blocks. The budget covers database pages, excluding WAL and other files. A crash can lose the open minute. Treat operational graphs as estimates.

## Updates and rollback

Back up the database after a clean stop. Retain the existing cc-history mount, env list, veth, gateway, ifIndex mapping and exporter. Verify the new archive. Stop the old container, wait for S, and recreate only the container with the same lists and a new empty root directory. Start and verify before removing any obsolete image. To roll back, use the previous verified image and saved data. To stop a dedicated fresh exporter, disable Traffic Flow first and then stop the container. If targets are shared, disable only this collector's target. Preserve history and credentials until you have a verified backup. Remove only the objects you created. Do not format disks.

## Build and verify

Use Go 1.26.12 or compatible and Python 3.11+. Run these commands from this directory.

```sh
go mod verify
go vet ./...
go test -count=1 ./...
python build.py
```

The build cross-compiles a static Linux AMD64 executable and assembles a reproducible Docker archive in bin. It checks the executable type, image digests, publisher metadata and offline setup branding. The image includes dependency license notices. Dashboard About and the setup page show **Publisher: CloudCoreSoft**. No Windows application or runtime installer is required.
