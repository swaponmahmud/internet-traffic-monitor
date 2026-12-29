# CloudCore SFTP

CloudCoreSoft's file transfer client for x64 PCs running Windows 10 or Windows 11. Browse this PC and a remote server or S3 bucket side by side and upload or download multiple files and subfolders.

The window uses an acrylic backdrop when Windows transparency is available. File lists and form fields use readable surfaces, and the backdrop falls back to a solid gradient when transparency is unavailable.

## Install

Run `Setup.exe` with permission to install software. Setup uses a compatible x64 .NET Desktop Runtime 10 when available. Otherwise, it downloads the pinned Microsoft installer over HTTPS, verifies its published SHA-512 and installs the runtime before installing CloudCore SFTP. An internet connection is required for the runtime download. If setup fails, open its log from the failure screen, resolve the reported problem and run `Setup.exe` again. Open **CloudCore SFTP** from the Start menu after installation.

## Connect and transfer

1. Get your server's host, SSH port, username and trusted OpenSSH `SHA256:` host-key fingerprint from your server administrator or hosting control panel. Port 22 is the default.
2. Choose **Connect…** to open **Site Manager**. Select a saved site or choose **New site** and select a protocol. **Save site** stores its connection settings before login. Type passwords, key passphrases, secret access keys and session tokens at login time.
3. Complete the fields for the selected protocol and choose **Login**. For SFTP and SCP, **Advanced** contains the SSH private key and trusted fingerprint fields. On a first connection, compare the offered server key with a trusted fingerprint before choosing **Matches · Connect**. After a successful login, the app remembers the verified fingerprint for the selected saved site.
4. Open the destination folder in the opposite pane. Use Ctrl or Shift to select several files or folders. Click **Upload →** or **← Download**, press F5 from the source pane, or drag the selection to the destination pane. You can also drag files and folders from Windows File Explorer into the server pane.
5. The **Transfer queue** opens when a transfer starts. Watch the current file's progress and each selected item's result. Collapse it to give the file panes more space. **Cancel batch** stops the active file after its current read or write and cancels pending items. Completed files and any folders already created remain.

Double-click a folder or press Enter to open it. The blue address bar shows which pane the top toolbar will use for **Rename** (F2), **New folder** (F7), **Delete** (F8), and **Refresh**. Delete asks for confirmation and supports files and empty directories. Folder transfers skip symbolic links and junctions.

## Working with multiple connections

Choose **+ New tab** or press **Ctrl+T** to open Site Manager for a new connection. Tabs keep their own server connection, local and remote folders, and transfer queue. A transfer can continue while you work in another tab. A blue dot marks a busy tab. Use **Ctrl+Tab** or **Ctrl+Shift+Tab** to switch tabs, and **Ctrl+W** or the tab's close button to close the current connection. Finish or cancel a running transfer before closing its tab.

| Protocol | Connection details |
| --- | --- |
| SFTP | Host, port (usually 22), and SSH username and password or key. Existing saved sites continue to use SFTP. |
| SCP | SSH credentials, a server-side `scp` program, and a POSIX shell with GNU file tools for browsing and file management. |
| FTP | Host, port (usually 21), and FTP username and password. Use only on trusted networks because FTP sends data in plain text. |
| FTPS (explicit TLS) | Host, port (usually 21), and FTP credentials. The server certificate must be trusted by Windows. |
| WebDAV | Full server URL including the WebDAV base path. Use HTTPS for encrypted traffic. Username and password use HTTP Basic authentication. |
| Amazon S3 | An existing general-purpose bucket, its AWS region, an access key ID and secret access key. Enter a temporary session token under **Advanced** when applicable. S3 uploads through this client support objects up to 5 GiB. Rename is available for the filesystem protocols. |

## Build and verify

From this directory, use PowerShell with .NET 10 SDK and access to NuGet.

```powershell
.\Packaging\Build-Setup.ps1 -OutputDirectory .\artifacts\release\1.5.0
dotnet build .\Smoke\Smoke.csproj -c Release
python -m pip install paramiko pyftpdlib pyopenssl
python .\Smoke\sftp_fixture.py .\Smoke\bin\Release\net10.0-windows\Smoke.exe
python .\Smoke\protocol_fixtures.py .\Smoke\bin\Release\net10.0-windows\Smoke.exe
```

This command writes `artifacts/release/1.5.0/Setup.exe`. The build checks the application, bootstrapper and MSI publisher metadata. The smoke tests use local services for authentication, browsing, file management and byte-for-byte uploads and downloads.

Before publishing, run the exact `Setup.exe` from the release build on clean x64 Windows 10 and Windows 11 snapshots. Test each OS once without Desktop Runtime 10 and once with a compatible x64 runtime already installed. In the first case, inspect the setup log for a downloaded and installed prerequisite. In the second, inspect the log for prerequisite detection and no download. In both cases, open the installed Start menu entry and verify the About window. An interactive Windows PowerShell session can automate the About check:

```powershell
.\Packaging\Verify-About.ps1 -AppExe "$env:ProgramFiles\CloudCoreSoft\CloudCore SFTP\CloudCoreSftp.exe"
```

For release, use the project tag `cloudcore-sftp-v1.5.0` and attach the tested `Setup.exe` to the public GitHub Release. The release notes and installation steps belong on that release page.
