"""Make a private review snapshot from an explicit manifest, never the working tree."""
from pathlib import Path
import re
from xml.etree import ElementTree
from zipfile import ZIP_DEFLATED, ZipFile

root = Path.cwd().resolve()
version = ElementTree.parse("Directory.Build.props").findtext(".//Version")
if not version or not re.fullmatch(r"[0-9a-z.-]+",version):
    raise ValueError("Invalid version")
entries = {}
for name in Path("tools/source.txt").read_text(encoding="utf8").splitlines():
    path = Path(name)
    if (not name or path.is_absolute() or path.resolve() != root / path
            or ".." in path.parts or path.as_posix() != name or ":" in name
            or path.parts[0] in (".lab", ".git", "dist") or name in entries):
        raise ValueError(name)
    data = path.read_bytes()
    if path.suffix not in {".png", ".ico"}:
        text = data.decode("utf-8-sig")
        if re.search(r"(?i)[a-z]:[\\/]Users[\\/]|[A-Z]:[\\/]AI[\\/]Codex|sk-[a-z0-9_-]{32,}|-----BEGIN [A-Z ]*PRIVATE KEY-----",text):
            raise ValueError(f"Review private data in {name}")
    entries[name] = data
dest = Path(f"dist/Save-My-Quota-Source-{version}.zip")
dest.parent.mkdir(exist_ok=True)
with ZipFile(dest, "x", ZIP_DEFLATED) as z:
    for name,data in entries.items():
        z.writestr("SaveMyQuota/"+name,data)
with ZipFile(dest) as z:
    if z.testzip() or any(z.read("SaveMyQuota/"+k)!=v for k,v in entries.items()):
        raise ValueError("Bad source snapshot")
print(dest,len(entries))
