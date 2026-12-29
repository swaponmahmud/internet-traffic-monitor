# CloudCore SFTP 1.5.0

- Open multiple servers or sites at the same time with connection tabs.
- Keep a separate connection, local folder, remote folder and transfer queue in each tab. Transfers continue when you switch tabs.
- Open or close tabs with **Ctrl+T** and **Ctrl+W**, and switch with **Ctrl+Tab** or **Ctrl+Shift+Tab**.

Run the 1.5.0 `Setup.exe` to install or update on x64 Windows 10 or Windows 11.

# CloudCore SFTP 1.4.1

- Add an acrylic backdrop to the main workspace, Site Manager, and application dialogs.
- Use translucent surfaces and keep file tables and input fields easy to read.
- Fall back to a solid gradient when the Windows compositor or transparency preference prevents blur.

Run the 1.4.1 `Setup.exe` to install or update on x64 Windows 10 or Windows 11.

# CloudCore SFTP 1.4.0

- Choose SFTP, SCP, FTP, explicit FTPS, WebDAV, or Amazon S3 in Site Manager.
- Use protocol-specific login fields and save each site's selected protocol.
- Use the Fluent-styled Site Manager, file panes, transfer queue and dialogs.
- Browse an existing S3 bucket and transfer objects up to 5 GiB per upload. See the protocol notes in the README.

Run the 1.4.0 `Setup.exe` to install or update on x64 Windows 10 or Windows 11.

# CloudCore SFTP 1.3.0

- Open **Site Manager** from Connect. Select a saved site from the list or set up a new one in the adjacent form.
- Save a site before logging in. Connection settings are saved locally and passwords and private-key passphrases stay in the current sign-in form.
- Keep the verified fingerprint for a saved site after login. Existing saved sites open in Site Manager.

Run the 1.3.0 `Setup.exe` to install or update on x64 Windows 10 or Windows 11.

# CloudCore SFTP 1.2.1

- Simplify password sign-in by moving the SSH private key and manual server fingerprint fields into **Advanced**.
- Review a new server's key before sending credentials. Saved sites continue to use their verified fingerprints.

Run the 1.2.1 `Setup.exe` to install or update on x64 Windows 10 or Windows 11.

# CloudCore SFTP 1.2.0

- Put the connection and file commands in one toolbar.
- Fit more files in each pane with compact rows and a smaller header. The teal address bar identifies the active pane.
- Start with the transfer queue collapsed. It opens when a transfer starts, and the header shows the item count when collapsed.

Run the 1.2.0 `Setup.exe` to install or update on x64 Windows 10 or Windows 11.

# CloudCore SFTP 1.1.1

- Leave the fingerprint blank on a first connection to review the offered SHA-256 key before signing in. Compare it with your hosting panel or an independently supplied fingerprint and approve it only if it matches.
- A matching saved site reuses its verified fingerprint. A different server key blocks authentication. Named sites are saved after the connection succeeds.

Run the 1.1.1 `Setup.exe` to install or update on x64 Windows 10 or Windows 11.

# CloudCore SFTP 1.1.0

- Resize the two file panes. Sort by name, type, size or last modified time.
- Select multiple files and directories and transfer them with the arrow buttons, F5 or drag-and-drop. Drop files and folders from Windows File Explorer into the SFTP pane to upload them.
- Watch per-item results in the transfer queue and cancel active and pending transfers. Completed files remain in place.
- Save named sites with the address, username, trusted fingerprint and SSH key path. Passwords and key passphrases are entered separately on each connection.
- Create folders, rename entries, and delete files and empty folders from either pane.

Run the 1.1.0 `Setup.exe` to install or update on x64 Windows 10 or Windows 11. Transfers preserve existing paths with the same name. Folder transfers skip symbolic links and junctions.

# CloudCore SFTP 1.0.0

- Browse local and SFTP server folders side by side.
- Connect with a password or SSH private key, including encrypted private keys. Verify the server's OpenSSH SHA-256 fingerprint before authentication.
- Upload and download individual files while preserving existing files with the same name.
- Use `Setup.exe` on x64 Windows 10 or Windows 11. Setup acquires Microsoft .NET Desktop Runtime 10 when the compatible x64 runtime is missing.

Run `Setup.exe`, then open CloudCore SFTP from the Start menu. Have the trusted server fingerprint ready when connecting. This version supports individual file transfers over SFTP.
