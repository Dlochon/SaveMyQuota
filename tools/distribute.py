"""Create the two user downloads from a verified signed updater archive."""
import base64, hashlib, os, subprocess, tempfile, sys
from pathlib import Path
from xml.etree import ElementTree
from zipfile import ZipFile, ZIP_DEFLATED
import re

version = ElementTree.parse("Directory.Build.props").findtext(".//Version")
if not re.fullmatch(r"[0-9a-z.-]+",version):
    raise ValueError("Invalid version")
dist=Path("dist").resolve()
feed=dist/f"Save-My-Quota-{version}.zip"
portable=dist/f"Save-My-Quota-Portable-{version}.zip"
setup=dist/f"Save-My-Quota-Setup-{version}.exe"
csc=Path(os.environ["SystemRoot"])/"Microsoft.NET/Framework64/v4.0.30319/csc.exe"
def run(*args):
    p=subprocess.run(args, timeout=90, creationflags=subprocess.CREATE_NO_WINDOW,
                     stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
    if p.stdout: print(p.stdout.decode("mbcs","replace"))
    p.check_returncode()
def sha(path):
    return hashlib.sha256(path.read_bytes()).digest()

if setup.exists() or portable.exists():
    raise FileExistsError("Use a clean distribution directory")
with tempfile.TemporaryDirectory(dir=dist) as work:
    tmp=Path(work)
    with ZipFile(feed) as z:
        if z.testzip() or any(not n.startswith("CodexReserve/") or ".." in n or ":" in n or "\\" in n for n in z.namelist()):
            raise ValueError("Malformed update archive")
        # Verify using the locally built updater, before distributing any files.
        staged=tmp/"verify"
        z.extractall(staged)
        verifier=staged/"CodexReserve/Update"
        for ext in (".exe",".dll",".runtimeconfig.json",".deps.json"):
            name="UpdateSaveMyQuota"+ext
            if sha(verifier/name)!=sha(dist/"UpdateWindows"/name):
                raise ValueError("Mixed build")
        run(verifier/"UpdateSaveMyQuota.exe","--test-package",feed)
        user=tmp/portable.name
        with ZipFile(user,"x",ZIP_DEFLATED) as out:
            out.writestr("Save My Quota/Save My Quota.exe",z.read("CodexReserve/Update/Entry.exe"))
            out.writestr("Save My Quota/快速开始.txt",z.read("CodexReserve/快速开始.txt"))
            for name in z.namelist():
                out.writestr("Save My Quota/Resources/"+name.split("/",1)[1],z.read(name))
    with ZipFile(user) as z:
        if z.testzip(): raise ValueError("Portable ZIP verification failed")
    generated=tmp/"Build.cs"
    generated.write_text('static class Build { internal const string Version="'+version+'"; internal const string Hash="'+base64.b64encode(sha(user)).decode()+'"; }',encoding="utf8")
    reg=Path("Setup/Registration.cs")
    common=[csc,"/nologo","/platform:x64","/codepage:65001","/r:System.IO.Compression.dll","/r:Microsoft.CSharp.dll",
            "/win32icon:Windows\\Quota.ico","/win32manifest:Setup\\Setup.manifest","/resource:"+str(user)+",portable.zip",
            Path("Setup/Install.cs"),reg,Path("Setup/Remnants.cs"),"/r:System.Web.Extensions.dll",Path("Setup/Wizard.cs"),generated]
    run(csc,"/target:winexe","/out:"+str(tmp/setup.name),*common[1:])
    if "--test" in sys.argv:
        test=tmp/"test.exe"
        run(csc,"/target:exe","/main:Test","/out:"+str(test),*common[1:],Path("Setup/Test.cs"))
        run(test,dist)
    user.rename(portable)
    (tmp/setup.name).rename(setup)
for path in (setup,portable,feed):
    print(sha(path).hex(),path.name)
