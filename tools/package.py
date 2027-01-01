"""Package the Windows preview from the repository root, excluding local artifacts."""
import hashlib
import json
import os
import subprocess
import tempfile
from xml.etree import ElementTree
from pathlib import Path
import re
from zipfile import ZIP_DEFLATED, ZipFile

build = Path("dist/WindowPreview")
version = ElementTree.parse("Directory.Build.props").findtext(".//Version")
if not version or not re.fullmatch(r"[0-9a-z.-]+", version):
    raise ValueError("Invalid preview version")
output = Path(f"dist/Save-My-Quota-{version}.zip")
sums = output.with_suffix(".sha256")
for target in (output, sums):
    if target.exists():
        raise FileExistsError(target)
files = {name: build / name for name in Path("tools/runtime.txt").read_text().splitlines()}
for doc in ("LICENSE", "README.md", "README.en.md", "快速开始.txt", "PRIVACY.md", "docs/复工一次.md",
            "docs/验收步骤.md", "docs/overview.png"):
    files[doc] = Path(doc)

def verify_versions(paths):
    for path in paths:
        if path.name.endswith(".deps.json"):
            libs = json.loads(path.read_bytes())["libraries"]
            app = path.name.removesuffix(".deps.json")
            if f"{app}/{version}" not in libs or any(
                    key.startswith("Core/") and key != f"Core/{version}" for key in libs):
                raise ValueError(f"Stale assembly manifest: {path}")
        if path.name in ("README.md", "README.en.md", "快速开始.txt", "验收步骤.md"):
            if version not in path.read_text(encoding="utf-8-sig")[:160]:
                raise ValueError(f"Stale documentation: {path}")

verify_versions(files.values())
entries = {}
for name, path in files.items():
    data = path.read_bytes()
    # SDK apphosts carry their own upstream build path. Check our managed assemblies.
    if name.endswith(".dll") and re.search(rb"[a-z]:[\\/][^\x00\r\n]{0,240}\.pdb", data, re.I):
        raise ValueError(f"Absolute symbol path in {name}")
    if name.endswith(".md"):
        for link in re.findall(r'\]\(([^)]+)\)|src="([^"]+)"', data.decode("utf8")):
            target = link[0] or link[1]
            if not target.startswith(("https://","mailto:")) and (path.parent / target).as_posix() not in files:
                raise ValueError(f"Missing package link in {name}: {target}")
    entries["CodexReserve/" + name] = data

def pack(path, content):
    with ZipFile(path, "x", ZIP_DEFLATED) as archive:
        for name, data in content.items():
            archive.writestr(name, data)
    with ZipFile(path) as archive:
        if archive.namelist() != list(content) or any(archive.read(k) != v for k, v in content.items()):
            raise ValueError("Archive verification failed")

updater = Path("dist/UpdateWindows/UpdateSaveMyQuota.exe")
parts = [updater.with_suffix(ext) for ext in (".exe",".dll",".deps.json",".runtimeconfig.json")]
verify_versions(parts)
with tempfile.TemporaryDirectory(dir=output.parent) as folder:
    bundle = Path(folder) / output.name
    for part in parts:
        entries["CodexReserve/Update/"+part.name] = part.read_bytes()
    entries["CodexReserve/Update/Entry.exe"] = (build / "Save My Quota.exe").read_bytes()
    manifest = Path(folder).resolve() / "update.json"
    signature = manifest.with_suffix(".sig")
    manifest.write_text(json.dumps({"Version": version, "Files": {
        k.removeprefix("CodexReserve/"): hashlib.sha256(v).hexdigest().upper()
        for k,v in entries.items()}},sort_keys=True),encoding="utf8")
    if not os.environ.get("SMQ_SIGNING_FILE"):
        raise ValueError("Official update package requires SMQ_SIGNING_FILE. For local builds run dist/WindowPreview/CodexReserve.exe.")
    subprocess.run(["pwsh","-NoProfile","-File","tools/sign.ps1",manifest,signature],
                   timeout=45,check=True,creationflags=subprocess.CREATE_NO_WINDOW)
    for item in (manifest,signature):
        entries["CodexReserve/"+item.name]=item.read_bytes()
    pack(bundle,entries)
    with ZipFile(bundle) as archive:
        archive.extractall(folder)
    shipped=Path(folder)/"CodexReserve"/"Update"/updater.name
    for args in (["--self-test"],["--test-package",bundle.resolve()]):
        subprocess.run([shipped,*args],timeout=60,check=True,creationflags=subprocess.CREATE_NO_WINDOW)
    line=hashlib.sha256(bundle.read_bytes()).hexdigest()+"  "+output.name
    os.rename(bundle,output)
    with sums.open("x",encoding="ascii",newline="\n") as stream:
        stream.write(line+"\n")
    print(line)
