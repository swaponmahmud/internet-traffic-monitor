"""Exercise file transfer adapters against disposable loopback services."""

import base64
from contextlib import ExitStack
from datetime import UTC, datetime, timedelta
import hashlib
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import io
from ipaddress import ip_address
import os
from pathlib import Path
import shlex
import socket
import subprocess
import sys
import tempfile
import threading
from urllib.parse import parse_qs, quote, unquote, urlsplit
import xml.etree.ElementTree as ET

import paramiko
from pyftpdlib.authorizers import DummyAuthorizer
from pyftpdlib.handlers import FTPHandler, TLS_FTPHandler
from pyftpdlib.servers import FTPServer
from cryptography import x509
from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import rsa
from cryptography.x509.oid import NameOID

from sftp_fixture import Login


def chunks(stream):
    parts = []
    while (length := int(stream.readline().split(b";", 1)[0], 16)):
        parts.append(stream.read(length))
        stream.read(2)
    return b"".join(parts)


class HttpFixture(BaseHTTPRequestHandler):
    objects = {}
    folders = {""}

    def log_message(self, *_args):
        pass

    def receive(self):
        if self.headers.get("Transfer-Encoding", "").lower() == "chunked":
            body = chunks(self.rfile)
        else:
            body = self.rfile.read(int(self.headers.get("Content-Length", "0")))
        return chunks(io.BytesIO(body)) if self.headers.get("Content-Encoding") == "aws-chunked" else body

    def reply(self, status, body=b"", content_type="application/octet-stream", etag_body=None):
        self.send_response(status)
        self.send_header("Content-Type", content_type)
        self.send_header("Content-Length", str(len(body)))
        digest = hashlib.md5(body if etag_body is None else etag_body, usedforsecurity=False).hexdigest()
        self.send_header("ETag", f'"{digest}"')
        self.end_headers()
        self.wfile.write(body)

    def xml(self, status, node):
        self.reply(status, ET.tostring(node, encoding="utf-8"), "application/xml")

    def route(self):
        path = unquote(urlsplit(self.path).path)
        if path.startswith("/dav/"):
            return "dav", path.removeprefix("/dav/").rstrip("/")
        return "s3", path.removeprefix("/fixture-bucket").lstrip("/")

    def do_PROPFIND(self):
        self.receive()
        mode, path = self.route()
        if mode != "dav" or path not in self.folders:
            self.reply(404)
            return
        root = ET.Element("{DAV:}multistatus")
        prefix = path + "/" if path else ""
        entries = [path]
        if self.headers["Depth"] == "1":
            entries += [item for item in self.folders | set(self.objects) if item != path
                        and item.startswith(prefix) and "/" not in item[len(prefix):]]
        for item in entries:
            folder = item in self.folders
            response = ET.SubElement(root, "{DAV:}response")
            ET.SubElement(response, "{DAV:}href").text = "/dav/" + quote(item) + ("/" if item and folder else "")
            propstat = ET.SubElement(response, "{DAV:}propstat")
            ET.SubElement(propstat, "{DAV:}status").text = "HTTP/1.1 200 OK"
            prop = ET.SubElement(propstat, "{DAV:}prop")
            resource = ET.SubElement(prop, "{DAV:}resourcetype")
            if folder:
                ET.SubElement(resource, "{DAV:}collection")
            else:
                ET.SubElement(prop, "{DAV:}getcontentlength").text = str(len(self.objects[item]))
        self.xml(207, root)

    def do_MKCOL(self):
        _, path = self.route()
        if path in self.folders:
            self.reply(405)
        else:
            self.folders.add(path)
            self.reply(201)

    def do_MOVE(self):
        _, path = self.route()
        target = unquote(urlsplit(self.headers["Destination"]).path).removeprefix("/dav/").rstrip("/")
        if target in self.objects:
            self.reply(412)
        else:
            self.objects[target] = self.objects.pop(path)
            self.reply(201)

    def do_PUT(self):
        _, path = self.route()
        data = self.receive()
        if self.headers.get("If-None-Match") == "*" and path in self.objects:
            self.reply(412)
        else:
            self.objects[path] = data
            self.reply(200, etag_body=data)

    def do_GET(self):
        mode, path = self.route()
        query = parse_qs(urlsplit(self.path).query)
        if mode == "s3" and query.get("list-type") == ["2"]:
            prefix = query.get("prefix", [""])[0]
            delimiter = query.get("delimiter", [""])[0]
            root = ET.Element("ListBucketResult", xmlns="http://s3.amazonaws.com/doc/2006-03-01/")
            ET.SubElement(root, "Name").text = "fixture-bucket"
            ET.SubElement(root, "IsTruncated").text = "false"
            groups = set()
            for key, item in self.objects.items():
                if not key.startswith(prefix):
                    continue
                suffix = key[len(prefix):]
                if delimiter and delimiter in suffix:
                    groups.add(prefix + suffix.split(delimiter, 1)[0] + delimiter)
                else:
                    entry = ET.SubElement(root, "Contents")
                    ET.SubElement(entry, "Key").text = key
                    ET.SubElement(entry, "Size").text = str(len(item))
                    ET.SubElement(entry, "LastModified").text = "2026-12-01T00:00:00.000Z"
            for group in sorted(groups):
                ET.SubElement(ET.SubElement(root, "CommonPrefixes"), "Prefix").text = group
            self.xml(200, root)
        elif path in self.objects:
            self.reply(200, self.objects[path])
        else:
            self.reply(404)

    def do_DELETE(self):
        _, path = self.route()
        self.objects.pop(path, None)
        self.folders.discard(path)
        self.reply(204)


class ScpLogin(Login):
    def __init__(self, key, root):
        super().__init__(key, [])
        self.root = root

    def check_channel_exec_request(self, channel, command):
        args = shlex.split(command.decode())
        threading.Thread(target=self.dispatch, args=(channel, args), daemon=True).start()
        return True

    def local(self, path):
        result = (self.root / path.lstrip("/")).resolve()
        if not result.is_relative_to(self.root):
            raise ValueError("Outside fixture root.")
        return result

    def dispatch(self, channel, args):
        code = 0
        try:
            op = args[0]
            if op == "printf":
                channel.sendall(b"/\0")
            elif op == "cd":
                if not self.local(args[2]).is_dir():
                    raise FileNotFoundError(args[2])
                channel.sendall(args[2].encode() + b"\0")
            elif op == "find":
                fields = []
                for item in self.local(args[1]).iterdir():
                    info = item.stat()
                    fields += [item.name, "d" if item.is_dir() else "f", str(info.st_size), str(info.st_mtime)]
                if fields:
                    channel.sendall(("\0".join(fields) + "\0").encode())
            elif op == "mkdir":
                self.local(args[-1]).mkdir()
            elif op == "rmdir":
                self.local(args[-1]).rmdir()
            elif op == "rm":
                self.local(args[-1]).unlink(missing_ok="-f" in args)
            elif op == "test":
                code = int(self.local(args[3]).exists())
            elif op == "ln":
                os.link(self.local(args[-2]), self.local(args[-1]))
            elif op == "mv":
                self.local(args[3]).rename(self.local(args[4]))
            elif op == "scp":
                self.scp(channel, args)
            else:
                raise ValueError(f"Unsupported fixture command: {op}")
        except (OSError, ValueError) as error:
            code = 1
            channel.send_stderr(str(error).encode())
        finally:
            channel.send_exit_status(code)
            channel.close()

    def scp(self, channel, args):
        path = self.local(args[-1])
        with channel.makefile("rb") as source:
            if "-t" in args or "-td" in args:
                channel.sendall(b"\0")
                header = source.readline().split(b" ", 2)
                name = header[2].rstrip(b"\n").decode()
                if Path(name).name != name:
                    raise ValueError("Unexpected SCP path.")
                channel.sendall(b"\0")
                (path / name).write_bytes(source.read(int(header[1])))
                if source.read(1) != b"\0":
                    raise ValueError("Missing SCP acknowledgement.")
                channel.sendall(b"\0")
            else:
                if source.read(1) != b"\0":
                    raise ValueError("Missing SCP acknowledgement.")
                data = path.read_bytes()
                channel.sendall(f"C0644 {len(data)} {path.name}\n".encode())
                if source.read(1) != b"\0":
                    raise ValueError("Missing SCP acknowledgement.")
                channel.sendall(data + b"\0")
                source.read(1)


def run(executable):
    artifacts = Path(__file__).resolve().parents[1] / "artifacts"
    artifacts.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=artifacts) as temporary, ExitStack() as stack:
        root = Path(temporary)

        def exercise(mode, endpoint, *extra):
            scratch = root / mode
            scratch.mkdir()
            subprocess.run([executable, "protocols", mode, str(endpoint), str(scratch), *extra],
                           check=True, timeout=45)

        ftp_root = root / "ftp-root"
        ftp_root.mkdir()
        authorizer = DummyAuthorizer()
        authorizer.add_user("fixture", "test-password", str(ftp_root), perm="elradfmw")
        class LocalFtpHandler(FTPHandler):
            pass
        LocalFtpHandler.authorizer = authorizer
        ftp = FTPServer(("127.0.0.1", 0), LocalFtpHandler)
        stack.callback(ftp.close_all)
        threading.Thread(target=ftp.serve_forever, kwargs={"handle_exit": False}, daemon=True).start()
        exercise("ftp", ftp.socket.getsockname()[1])

        private_key = rsa.generate_private_key(public_exponent=65537, key_size=2048)
        subject = x509.Name([x509.NameAttribute(NameOID.COMMON_NAME, "loopback fixture")])
        now = datetime.now(UTC)
        certificate = (x509.CertificateBuilder().subject_name(subject).issuer_name(subject)
                       .public_key(private_key.public_key()).serial_number(x509.random_serial_number())
                       .not_valid_before(now - timedelta(minutes=1)).not_valid_after(now + timedelta(hours=1))
                       .add_extension(x509.SubjectAlternativeName([x509.IPAddress(ip_address("127.0.0.1"))]), False)
                       .sign(private_key, hashes.SHA256()))
        certificate_path = root / "loopback-cert.pem"
        key_path = root / "loopback-key.pem"
        certificate_path.write_bytes(certificate.public_bytes(serialization.Encoding.PEM))
        key_path.write_bytes(private_key.private_bytes(serialization.Encoding.PEM, serialization.PrivateFormat.PKCS8,
                                                       serialization.NoEncryption()))

        class LocalFtpsHandler(TLS_FTPHandler):
            certfile = str(certificate_path)
            keyfile = str(key_path)
            tls_control_required = True
            tls_data_required = True

        LocalFtpsHandler.authorizer = authorizer
        ftps = FTPServer(("127.0.0.1", 0), LocalFtpsHandler, ioloop=type(ftp.ioloop)())
        stack.callback(ftps.close_all)
        threading.Thread(target=ftps.serve_forever, kwargs={"handle_exit": False}, daemon=True).start()
        exercise("ftps", ftps.socket.getsockname()[1], certificate.fingerprint(hashes.SHA1()).hex())

        for mode in ("webdav", "s3"):
            handler = type("IsolatedHttp", (HttpFixture,), {"objects": {}, "folders": {""}})
            http = ThreadingHTTPServer(("127.0.0.1", 0), handler)
            stack.callback(http.server_close)
            stack.callback(http.shutdown)
            threading.Thread(target=http.serve_forever, daemon=True).start()
            exercise(mode, f"http://127.0.0.1:{http.server_port}" + ("/dav/" if mode == "webdav" else ""))

        scp_root = root / "scp-root"
        scp_root.mkdir()
        listener = stack.enter_context(socket.socket())
        listener.bind(("127.0.0.1", 0))
        listener.listen()
        key = paramiko.ECDSAKey.generate()
        fingerprint = "SHA256:" + base64.b64encode(hashlib.sha256(key.asbytes()).digest()).decode().rstrip("=")
        transports = []

        def serve():
            for _ in range(2):
                peer, _ = listener.accept()
                transport = paramiko.Transport(peer)
                transports.append(transport)
                transport.add_server_key(key)
                transport.start_server(server=ScpLogin(key, scp_root), event=threading.Event())

        threading.Thread(target=serve, daemon=True).start()
        try:
            exercise("scp", listener.getsockname()[1], fingerprint)
        finally:
            for transport in transports:
                transport.close()


if __name__ == "__main__":
    run(str(Path(sys.argv[1]).resolve()))
