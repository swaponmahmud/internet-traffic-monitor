"""Run the tab UI with two separately authenticated loopback SSH endpoints."""

import base64
from contextlib import ExitStack
import hashlib
import os
from pathlib import Path
import socket
import subprocess
import sys
import tempfile
import threading
import time

import paramiko

artifacts = Path(__file__).resolve().parent
sys.path.insert(0, str(artifacts.parent / "Smoke"))
from sftp_fixture import Files, Login


class DelayedWriter:
    def __init__(self, stream, directory):
        self.stream = stream
        self.directory = directory

    def write(self, data):
        (self.directory / "first-blocked").touch()
        expires = time.monotonic() + 25
        while not (self.directory / "allow-first").exists():
            if time.monotonic() >= expires:
                raise OSError("Transfer gate timed out.")
            time.sleep(0.04)
        return self.stream.write(data)

    def __getattr__(self, attr):
        return getattr(self.stream, attr)


class DelayedFiles(Files):
    def open(self, path, flags, attr):
        handle = super().open(path, flags, attr)
        if isinstance(handle, paramiko.SFTPHandle) and flags & os.O_WRONLY:
            handle.writefile = DelayedWriter(handle.writefile, self.root.parent)
        return handle


def endpoint(stack, host, root, files):
    listener = stack.enter_context(socket.socket())
    listener.bind((host, 0))
    listener.listen()
    host_key = paramiko.ECDSAKey.generate()
    digest = hashlib.sha256(host_key.asbytes()).digest()
    fingerprint = "SHA256:" + base64.b64encode(digest).decode().rstrip("=")
    auth = []
    transports = []

    def listen():
        while True:
            try:
                peer, _ = listener.accept()
            except OSError:
                return
            transport = paramiko.Transport(peer)
            transports.append(transport)
            transport.add_server_key(host_key)
            transport.set_subsystem_handler("sftp", paramiko.SFTPServer, files, root)
            transport.start_server(server=Login(host_key, auth), event=threading.Event())

    threading.Thread(target=listen, daemon=True).start()

    def close_transports():
        for transport in transports:
            transport.close()

    stack.callback(close_transports)
    return str(listener.getsockname()[1]), fingerprint, auth


with tempfile.TemporaryDirectory(dir=artifacts) as temporary, ExitStack() as stack:
    scratch = Path(temporary)
    first = scratch / "server-a"
    second = scratch / "server-b"
    (first / "projects").mkdir(parents=True)
    (second / "releases").mkdir(parents=True)
    (first / "projects" / "server-one.txt").write_text("A", encoding="ascii")
    (second / "releases" / "server-two.txt").write_text("B", encoding="ascii")
    port_a, fingerprint_a, auth_a = endpoint(stack, "127.0.0.1", first, DelayedFiles)
    port_b, fingerprint_b, auth_b = endpoint(stack, "127.0.0.2", second, Files)

    try:
        subprocess.run([
            "powershell.exe", "-NoProfile", "-STA", "-ExecutionPolicy", "Bypass", "-File",
            str(artifacts / "verify-tabs.ps1"), str(Path(sys.argv[1]).resolve()),
            port_a, fingerprint_a, port_b, fingerprint_b, str(scratch),
            str(artifacts / "connection-tabs-1.5.0.png"),
        ], check=True, timeout=100)
        assert auth_a == auth_b == ["password"], (auth_a, auth_b)
    finally:
        (scratch / "allow-first").touch()
