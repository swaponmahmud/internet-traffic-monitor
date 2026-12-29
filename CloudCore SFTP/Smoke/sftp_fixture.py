"""Run the .NET smoke executable against a disposable loopback SFTP server."""

import base64
import hashlib
import os
from pathlib import Path
import socket
import subprocess
import sys
import tempfile
import threading

import paramiko


class Login(paramiko.ServerInterface):
    def __init__(self, key, auth_methods):
        self.key = key
        self.auth_methods = auth_methods

    def get_allowed_auths(self, _username):
        return "password,publickey"

    def check_auth_password(self, username, password):
        self.auth_methods.append("password")
        if (username, password) == ("fixture", "test-password"):
            return paramiko.AUTH_SUCCESSFUL
        return paramiko.AUTH_FAILED

    def check_auth_publickey(self, username, key):
        self.auth_methods.append("publickey")
        if username == "fixture" and key == self.key:
            return paramiko.AUTH_SUCCESSFUL
        return paramiko.AUTH_FAILED

    def check_channel_request(self, kind, _channel_id):
        if kind == "session":
            return paramiko.OPEN_SUCCEEDED
        return paramiko.OPEN_FAILED_ADMINISTRATIVELY_PROHIBITED


class Files(paramiko.SFTPServerInterface):
    def __init__(self, server, root):
        super().__init__(server)
        self.root = root

    def local_path(self, remote):
        path = (self.root / self.canonicalize(remote).lstrip("/")).resolve()
        if not path.is_relative_to(self.root):
            raise PermissionError("Outside fixture root")
        return path

    def list_folder(self, path):
        try:
            return [paramiko.SFTPAttributes.from_stat(item.stat(), item.name)
                    for item in self.local_path(path).iterdir()]
        except OSError as error:
            return paramiko.SFTPServer.convert_errno(error.errno)

    def stat(self, path):
        try:
            return paramiko.SFTPAttributes.from_stat(self.local_path(path).stat())
        except OSError as error:
            return paramiko.SFTPServer.convert_errno(error.errno)

    lstat = stat

    def open(self, path, flags, _attr):
        try:
            descriptor = os.open(self.local_path(path), flags | os.O_BINARY, 0o600)
            handle = paramiko.SFTPHandle(flags)
            if flags & os.O_WRONLY:
                handle.writefile = os.fdopen(descriptor, "wb")
            else:
                handle.readfile = os.fdopen(descriptor, "rb")
            return handle
        except OSError as error:
            return paramiko.SFTPServer.convert_errno(error.errno)

    def rename(self, oldpath, newpath):
        try:
            self.local_path(oldpath).rename(self.local_path(newpath))
            return paramiko.SFTP_OK
        except OSError as error:
            return paramiko.SFTPServer.convert_errno(error.errno)

    def remove(self, path):
        try:
            self.local_path(path).unlink()
            return paramiko.SFTP_OK
        except OSError as error:
            return paramiko.SFTPServer.convert_errno(error.errno)

    def mkdir(self, path, _attributes):
        try:
            self.local_path(path).mkdir()
            return paramiko.SFTP_OK
        except OSError as error:
            return paramiko.SFTPServer.convert_errno(error.errno)

    def rmdir(self, path):
        try:
            self.local_path(path).rmdir()
            return paramiko.SFTP_OK
        except OSError as error:
            return paramiko.SFTPServer.convert_errno(error.errno)


def run(executable):
    scratch = Path(__file__).resolve().parents[1] / "artifacts"
    scratch.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=scratch) as temporary, socket.socket() as listener:
        directory = Path(temporary)
        root = directory / "sftp"
        (root / "files").mkdir(parents=True)
        host_key = paramiko.RSAKey.generate(2048)
        user_key = paramiko.ECDSAKey.generate()
        key_file = directory / "fixture-key"
        user_key.write_private_key_file(str(key_file), password="test-passphrase")
        digest = hashlib.sha256(host_key.asbytes()).digest()
        fingerprint = "SHA256:" + base64.b64encode(digest).decode().rstrip("=")
        listener.bind(("127.0.0.1", 0))
        listener.listen()
        auth_methods = []
        transports = []

        def listen():
            while True:
                try:
                    connection, _ = listener.accept()
                except OSError:
                    return
                transport = paramiko.Transport(connection)
                transports.append(transport)
                transport.add_server_key(host_key)
                transport.set_subsystem_handler("sftp", paramiko.SFTPServer, Files, root)
                transport.start_server(server=Login(user_key, auth_methods), event=threading.Event())

        worker = threading.Thread(target=listen, daemon=True)
        worker.start()
        try:
            subprocess.run(
                [executable, str(listener.getsockname()[1]), fingerprint, str(key_file), str(directory)],
                check=True, timeout=75,
            )
            if not auth_methods or auth_methods[0] != "password" or set(auth_methods[1:]) != {"publickey"}:
                raise AssertionError(f"Unexpected authentication requests: {auth_methods}")
        finally:
            listener.close()
            worker.join(timeout=2)
            for transport in transports:
                transport.close()


if __name__ == "__main__":
    run(str(Path(sys.argv[1]).resolve()))
