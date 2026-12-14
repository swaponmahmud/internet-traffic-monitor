"""Build Windows x64 using Go and NSIS. No system runtime download is required."""
import binascii
import hashlib
import json
import math
import os
from pathlib import Path
import re
import struct
import subprocess
import sys
import zlib

ROOT = Path(__file__).resolve().parents[1]
SRC = (ROOT / "main.go").read_text(encoding="utf-8")
TITLE = "CloudCore NetFlow Monitor"
OUT = ROOT / "bin" / "windows"
EXE = "CloudCoreNetFlow.exe"


def const(name):
    return re.search(r'const ' + name + r'\s*=\s*"([^"]+)"', SRC).group(1)


def icon(size):
    # Original activity mark. The same pulse is used in the dashboard header.
    line = [(4, 20), (9, 20), (14, 7), (19, 25), (23, 13), (28, 13)]
    segments = [(x,y,X-x,Y-y) for (x,y),(X,Y) in zip(line,line[1:])]
    def pixel(x,y):
        mask = math.hypot(max(0,abs(x-16)-7),max(0,abs(y-16)-7))
        edge = int(255*max(0,min(1, (8.7-mask)*size/32+.5)))
        nearest = 99
        for a,b,u,v in segments:
            t = max(0,min(1, ((x-a)*u+(y-b)*v)/(u*u+v*v)))
            nearest = min(nearest,math.hypot(x-a-t*u,y-b-t*v))
        white = max(0,min(1,(1.45-nearest)*size/32+.5))
        rgb = [int(c+(255-c)*white) for c in (27-y*.48,128-y*1.8,248-y*.82)]
        return bytes([*rgb,edge])
    rows = b''.join(b'\0'+b''.join(pixel((i+.5)*32/size,(j+.5)*32/size)
                         for i in range(size)) for j in range(size))
    def chunk(name,b):
        return struct.pack(">I",len(b))+name+b+struct.pack(">I",binascii.crc32(name+b))
    return (b'\x89PNG\r\n\x1a\n'+chunk(b'IHDR',struct.pack('>IIBBBBB',size,size,8,6,0,0,0))
            +chunk(b'IDAT',zlib.compress(rows,9))+chunk(b'IEND',b''))


def resources(version,pub):
    sizes = (16,24,32,48,64,128,256)
    images = [icon(s) for s in sizes]
    offset = 6+len(images)*16
    header = struct.pack("<HHH",0,1,len(images))
    for n,b in zip(sizes,images):
        header += struct.pack("<BBBBHHII", n%256,n%256,0,0,1,32,len(b),offset)
        offset += len(b)
    (OUT/"monitor.ico").write_bytes(header+b''.join(images))
    metadata = {key:pub for key in ("CompanyName","Company","Publisher","Manufacturer","Authors")}
    metadata.update(FileDescription=TITLE, ProductName=TITLE, OriginalFilename=EXE,
                    InternalName="CloudCoreNetFlow", ProductVersion=version, FileVersion=version,
                    LegalCopyright="Copyright "+pub)
    ver = version+".0"
    obj = {
        "RT_GROUP_ICON":{"APP":{"0000":"monitor.ico"}},
        "RT_RCDATA":{"LICENSES":{"0000":"NOTICE.txt"}},
        "RT_MANIFEST":{"#1":{"0409":{
            "identity":{"name":pub+".NetFlowMonitor","version":ver},
            "description":TITLE,"minimum-os":"win10","execution-level":"as invoker",
            "dpi-awareness":"system","long-path-aware":True,"use-common-controls-v6":True}}},
        "RT_VERSION":{"#1":{"0000":{"fixed":{"file_version":ver,"product_version":ver},
                                    "info":{"0409":metadata}}}},
    }
    (OUT/"resources.json").write_text(json.dumps(obj),encoding="utf-8")


def build():
    OUT.mkdir(parents=True,exist_ok=True)
    os.chdir(ROOT)
    os.environ.update(GOOS="windows",GOARCH="amd64",GOAMD64="v1",CGO_ENABLED="0",GOWORK="off")
    version,pub = const("version"),const("publisher")
    assert pub=="CloudCoreSoft" and const("website")=="https://cloudcoresoft.com/"
    go = lambda *a: subprocess.check_output(["go",*a],encoding="utf-8").strip()
    mod = go("list","-tags=desktop","-deps","-f",
             "{{with .Module}}{{if not .Main}}{{.Path}}@{{.Version}} {{.Dir}}{{end}}{{end}}",".")
    licenses = []
    for m in ["Go "+go("env","GOROOT")]+sorted(set(mod.splitlines())):
        if not m.strip():
            continue
        name,path = m.split(" ",1)
        for f in sorted(Path(path).glob("LICENSE*")):
            licenses.append(name+"\n"+f.read_text(encoding="utf-8",errors="replace"))
    (OUT/"NOTICE.txt").write_bytes("\n\n".join(licenses).encode())
    resources(version,pub)
    obj=ROOT/"netflow_windows_amd64.syso"
    if obj.exists():
        raise FileExistsError(obj)
    try:
        subprocess.run(["go-winres","make","--arch","amd64","--in",OUT/"resources.json",
                        "--out","netflow"],check=True)
        subprocess.run(["go","build","-tags=desktop","-mod=readonly","-buildvcs=false","-trimpath",
                        "-ldflags=-s -w -H=windowsgui","-o",OUT/EXE,"."],check=True)
    finally:
        obj.unlink(missing_ok=True)
    subprocess.run(["makensis","/V2","/DROOT="+str(OUT),"/DVERSION="+version,
                    "/DPUBLISHER="+pub,"/DWEBSITE="+const("website"),ROOT/"windows"/"setup.nsi"],check=True)
    digests=[]
    for filename in ["Setup.exe",EXE,"NOTICE.txt"]:
        data=(OUT/filename).read_bytes()
        if filename.endswith(".exe"):
            assert data[:2]==b"MZ" and pub.encode("utf-16-le") in data
            for key in ("CompanyName","Publisher","Manufacturer","Authors"):
                assert key.encode("utf-16-le") in data
        digests.append(hashlib.sha256(data).hexdigest()+"  "+filename+"\n")
    (OUT/"SHA256SUMS-Windows.txt").write_bytes("".join(digests).encode())
    print("".join(digests))


if __name__=="__main__":
    build()
