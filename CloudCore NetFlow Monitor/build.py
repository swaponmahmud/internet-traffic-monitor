"""Build a reproducible, single-layer Docker archive for RouterOS x86-64."""
import hashlib
import io
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tarfile

ROOT = Path(__file__).resolve().parent
SOURCE = (ROOT / "main.go").read_text(encoding="utf-8")
OUT = Path(sys.argv[1]).resolve() if len(sys.argv)>1 else ROOT/"bin"
OUT.mkdir(exist_ok=True, parents=True)
ENV = dict(os.environ, CGO_ENABLED="0", GOOS="linux", GOARCH="amd64", GOAMD64="v1", GOWORK="off")

def constant(name):
    return re.search(r'const '+name+r'\s*=\s*"([^"]+)"', SOURCE).group(1)

def go(*args):
    return subprocess.check_output(["go",*args],cwd=ROOT,env=ENV,encoding="utf-8").strip()

def sha(b):
    return hashlib.sha256(b).hexdigest()

def encode(v):
    return json.dumps(v,sort_keys=True,separators=(',',':')).encode()

def bundle(files):
    stream=io.BytesIO()
    with tarfile.open(fileobj=stream,mode="w",format=tarfile.USTAR_FORMAT) as tar:
        for name,content,mode in files:
            entry=tarfile.TarInfo(name)
            entry.mode=mode
            if content is None:
                entry.type=tarfile.DIRTYPE
                tar.addfile(entry)
            else:
                entry.size=len(content)
                tar.addfile(entry, io.BytesIO(content))
    return stream.getvalue()

def notices():
    texts=[]
    deps=go("list","-deps","-f","{{with .Module}}{{if not .Main}}{{.Path}}@{{.Version}} {{.Dir}}{{end}}{{end}}",".")
    for item in ["Go "+go("env","GOROOT")]+sorted(set(deps.splitlines())):
        if not item.strip():
            continue
        name,folder=item.split(" ",1)
        for f in sorted(Path(folder).glob("LICENSE*")):
            texts.append(name+" / "+f.name+"\n"+f.read_text(encoding="utf-8",errors="replace"))
    return "\n\n".join(texts).encode()

def build():
    version=constant("version")
    publisher=constant("publisher")
    go("build","-trimpath","-buildvcs=false","-ldflags=-s -w","-o",str(OUT/"collector"),".")
    binary=(OUT/"collector").read_bytes()
    layer=bundle([("collector",binary,0o755),("data",None,0o700),("NOTICE.txt",notices(),0o644)])
    digest=sha(layer)
    labels={"org.opencontainers.image."+k:v for k,v in {
        "title":"CloudCore NetFlow Monitor","version":version,"authors":publisher,"vendor":publisher,
        "url":constant("website")}.items()}
    for k in ("Publisher","Company","Manufacturer","Authors"):
        labels[k]=publisher
    config=encode({"architecture":"amd64","os":"linux","author":publisher,
        "config":{"Entrypoint":["/collector"],"WorkingDir":"/","Env":["GOMEMLIMIT=320MiB","GOMAXPROCS=2"],
                  "ExposedPorts":{"8443/tcp":{},"2055/udp":{}},"Labels":labels},
        "rootfs":{"type":"layers","diff_ids":["sha256:"+digest]},
        "history":[{"created_by":"CloudCore NetFlow Monitor"}]})
    cfg=sha(config)+".json"
    manifest=encode([{"Config":cfg,"RepoTags":["cloudcoresoft/netflow-monitor:"+version],"Layers":[digest+"/layer.tar"]}])
    path=OUT/"cloudcore-netflow-amd64.tar"
    path.write_bytes(bundle([(cfg,config,0o644),(digest+"/layer.tar",layer,0o644),("manifest.json",manifest,0o644)]))
    validate(path)
    page=OUT/"Setup-BN.html"
    setup=(ROOT/"setup.template.html").read_text(encoding="utf-8")
    for key,value in (("VERSION",version),("PUBLISHER",publisher),("URL",constant("website"))):
        setup=setup.replace("{{"+key+"}}",value)
    assert "Publisher: CloudCoreSoft" in setup and "https://cloudcoresoft.com/" in setup
    page.write_bytes(setup.encode())
    files=[path,page]
    for name in ("README.md","RELEASE-NOTES.md"):
        if (ROOT/name).exists():
            dest=OUT/name
            dest.write_bytes((ROOT/name).read_bytes().replace(b"\r\n",b"\n"))
            files.append(dest)
    checksum="".join(sha(p.read_bytes())+"  "+p.name+"\n" for p in files)
    (OUT/"SHA256SUMS.txt").write_bytes(checksum.encode())
    print(checksum)

def validate(path):
    with tarfile.open(path) as image:
        item=json.load(image.extractfile("manifest.json"))[0]
        raw=image.extractfile(item["Config"]).read()
        assert sha(raw)+".json"==item["Config"]
        conf=json.loads(raw)
        assert conf["architecture"]=="amd64" and conf["os"]=="linux"
        assert conf["author"]=="CloudCoreSoft"
        for key in ("org.opencontainers.image.vendor","org.opencontainers.image.authors","Company","Publisher","Manufacturer","Authors"):
            assert conf["config"]["Labels"][key]=="CloudCoreSoft"
        layer=image.extractfile(item["Layers"][0]).read()
        assert conf["rootfs"]["diff_ids"]==["sha256:"+sha(layer)]
        with tarfile.open(fileobj=io.BytesIO(layer)) as data:
            assert sorted(data.getnames())==["NOTICE.txt","collector","data"]
            binary=data.extractfile("collector").read()
            assert binary[:5]==b"\x7fELF\x02" and binary[18:20]==b"\x3e\x00"
            assert b"CloudCoreSoft" in binary and b"Publisher: {{PUBLISHER}}" in binary
            assert data.getmember("collector").mode==0o755
    print("Verified Linux/amd64, layer hashes, executable and publisher labels.")

if __name__=="__main__":
    build()
