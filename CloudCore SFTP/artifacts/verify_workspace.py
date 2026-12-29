import base64
import hashlib
from pathlib import Path
import socket
import subprocess
import sys
import tempfile
import threading

import paramiko

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "Smoke"))
from sftp_fixture import Files, Login

artifacts = Path(__file__).resolve().parent
with tempfile.TemporaryDirectory(dir=artifacts) as temporary, socket.socket() as listener:
    root = Path(temporary) / "sftp"
    (root / "files").mkdir(parents=True)
    for directory in ("assets", "config", "logs", "public"):
        (root / "files" / directory).mkdir()
    for filename in ("index.html", "manifest.json", "robots.txt", "styles.css"):
        (root / "files" / filename).write_text("fixture", encoding="ascii")
    host = paramiko.ECDSAKey.generate()
    fingerprint = "SHA256:" + base64.b64encode(hashlib.sha256(host.asbytes()).digest()).decode().rstrip("=")
    listener.bind(("127.0.0.1", 0))
    listener.listen(1)
    auth = []

    def serve():
        for _ in range(3):
            stream, _ = listener.accept()
            with paramiko.Transport(stream) as transport:
                transport.add_server_key(host)
                transport.set_subsystem_handler("sftp", paramiko.SFTPServer, Files, root)
                transport.start_server(server=Login(host, auth), event=threading.Event())
                transport.join(timeout=65)

    threading.Thread(target=serve, daemon=True).start()
    subprocess.run([
        "powershell.exe", "-NoProfile", "-STA", "-ExecutionPolicy", "Bypass", "-File",
        str(artifacts / "verify-workspace.ps1"), str(Path(sys.argv[1]).resolve()),
        str(listener.getsockname()[1]), fingerprint, temporary, str(artifacts / "workspace-1.5.0.png"),
    ], check=True, timeout=72)
    assert auth == ["password"]
