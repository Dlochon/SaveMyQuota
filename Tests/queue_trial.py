"""Isolated Windows queue experiment. No default daemon or user thread involved."""
import hashlib
import secrets
import socket
from datetime import datetime, timezone, timedelta
from tempfile import TemporaryDirectory
from isolated import (Server, Local, ThreadingHTTPServer, Path, environment, release, seen,
                      json, subprocess, sys, threading, time, shutil)


def iso(at):
    return at.isoformat()


def sample(account, target, at, left, reset, weekly):
    return dict(Account=account, Target=target, Allowed=True,
                Quota=dict(Sampled=iso(at), Windows=[
                    dict(Minutes=300, Remaining=left, Reset=iso(reset)),
                    dict(Minutes=10080, Remaining=50, Reset=iso(weekly))]))


def bridge(home, action, data):
    exe = Path(__file__).resolve().parent / "bin/Release/net8.0/Tests.exe"
    reply = subprocess.run([exe, "resume", action, home / "grant", json.dumps(data)],
                           cwd=home, capture_output=True, timeout=8, text=True)
    return reply.stdout.strip()


def wait_for(predicate, seconds=10):
    deadline = time.monotonic() + seconds
    while time.monotonic() < deadline:
        if predicate():
            return True
        time.sleep(.2)
    return False


def windows(sample):
    return {w["Minutes"]:w for w in sample["Quota"]["Windows"]}


def snapshot(exe, tid, turn):
    driver = Path(__file__).resolve().parent / "bin/Release/net8.0/Tests.exe"
    read = subprocess.run([driver,"resume-reading",exe],input=json.dumps(dict(Thread=tid,Turn=turn)),
                          capture_output=True,text=True,timeout=32)
    if read.returncode:
        raise RuntimeError("official reading unavailable")
    data=json.loads(read.stdout)
    views=windows(data)
    assert data["Allowed"] and set(views)=={300,10080}
    print(datetime.now().astimezone().isoformat(timespec="seconds"),
          "5h",views[300]["Remaining"],"week",views[10080]["Remaining"],
          "reset",views[300]["Reset"],flush=True)
    return data


def exercise(exe, home, port, live=False):
    (home/"config.toml").write_text(f"""model_provider = "reserve_local"
model = "gpt-5.4"
sandbox_mode = "read-only"
[model_providers.reserve_local]
name = "isolated"
base_url = "http://127.0.0.1:{port}/v1"
wire_api = "responses"
requires_openai_auth = false
request_max_retries = 0
stream_max_retries = 0
""", encoding="utf8")
    driver = Path(__file__).resolve().parent / "bin/Release/net8.0"
    binaries=[Path(exe),driver/"Tests.exe",driver/"Tests.dll",home/"config.toml"]
    def fingerprints():
        def fingerprint(p):
            with p.open("rb") as stream:
                return hashlib.file_digest(stream,"sha256").digest()
        return [fingerprint(p) for p in binaries]
    pristine=fingerprints()
    a = Server(exe,home)
    try:
        a.initialize()
        tid = a.call("thread/start",modelProvider="reserve_local",sandbox="read-only",cwd=str(home))["thread"]["id"]
        turn = a.call("turn/start",threadId=tid,input=[dict(type="text",text="TEST_ONE")])["turn"]["id"]
        assert wait_for(lambda: len(seen)==1)
        account = "A"*64
        target = hashlib.sha256((tid+turn).encode()).hexdigest().upper()
        now = datetime.now(timezone.utc)
        reset, weekly = now+timedelta(seconds=4), now+timedelta(days=2)
        low = sample(account,target,now,15,reset,weekly)
        floor=15
        if live:
            low=snapshot(exe,tid,turn)
            view=windows(low)[300]
            reset=datetime.fromisoformat(view["Reset"])
            floor=view["Remaining"]
            assert 15<floor<100 and timedelta(minutes=2)<reset-now<=timedelta(hours=5)
        assert bridge(home,"arm",dict(First=low,WeekFloor=10,Five=floor))=="Armed"
        a.call("turn/steer",threadId=tid,expectedTurnId=turn,input=[dict(type="text",
            text="Save My Quota: the configured remaining quota threshold was reached. Wrap up.")])
        release.set()
        def latest(owner):
            return owner.call("thread/turns/list",threadId=tid,limit=1,
                              sortDirection="desc",itemsView="notLoaded")["data"][0]
        assert wait_for(lambda: latest(a)["status"]=="completed")
        row=latest(a)
        assert row["id"]==turn and (tid,turn,"completed") in a.finished and any(x[0] for x in seen)
        evidence=dict(OptedIn=True,QuotaPause=True,Unfinished=True,ApprovalPending=False,
                      Last=dict(State=2,End=row["completedAt"],Duration=row["durationMs"]))
        assert bridge(home,"claim",dict(First=low,Last=low,Evidence=evidence))=="Waiting"
        print("live" if live else "simulated",floor,"%, owner confirmed stop, early resume blocked",flush=True)
    finally:
        a.close()
    if live:
        # No active Codex process, pending prompt, real model, or periodic account
        # polling during the wait. Abort on cancellation or changed executables.
        cancel=Path.cwd()/".lab"/"cancel-window-test"
        expires=reset+timedelta(minutes=15)
        def guard():
            if cancel.exists() or datetime.now(timezone.utc)>=expires or fingerprints()!=pristine:
                raise RuntimeError("cancelled, expired or installation changed")
        deadline=time.monotonic()+5*3600+900
        while datetime.now(timezone.utc)<reset+timedelta(seconds=12):
            if cancel.exists() or time.monotonic()>deadline:
                raise RuntimeError("cancelled or clock changed")
            time.sleep(5)
        for attempt in range(6):
            guard()
            try:
                first=snapshot(exe,tid,turn)
                time.sleep(4)
                last=snapshot(exe,tid,turn)
            except (RuntimeError,KeyError,subprocess.TimeoutExpired):
                time.sleep(24)
                continue
            if any(x["Account"]!=low["Account"] for x in (first,last)):
                raise RuntimeError("account changed")
            if all(windows(x)[300]["Remaining"]>floor and
                   datetime.fromisoformat(windows(x)[300]["Reset"])>reset for x in (first,last)):
                break
            time.sleep(24)
        else:
            raise RuntimeError("reset not confirmed")
        guard()
    # Use a fresh, explicit, authenticated loopback server. No inherited credentials.
    with socket.socket() as sock:
        sock.bind(("127.0.0.1",0))
        addr=sock.getsockname()
    url="ws://127.0.0.1:"+str(addr[1])
    key=secrets.token_hex(32)
    env=environment(home)
    server=subprocess.Popen([exe,"app-server","--listen",url,"--ws-auth","capability-token",
        "--ws-token-sha256",hashlib.sha256(key.encode()).hexdigest()],cwd=home,env=env,
        stdin=subprocess.DEVNULL,stdout=subprocess.DEVNULL,stderr=subprocess.PIPE)
    try:
        def connected():
            with socket.socket() as probe:
                probe.settimeout(.3)
                return probe.connect_ex(addr)==0
        assert wait_for(connected), "private server unavailable"
        assert wait_for(lambda:datetime.now(timezone.utc)>reset)
        def high():
            return sample(account,target,datetime.now(timezone.utc),98,reset+timedelta(hours=5),weekly)
        if not live:
            first=high()
            time.sleep(2.2)
            last=high()
        observer=Server(exe,home)
        try:
            observer.initialize()
            before=latest(observer)
            assert before["id"]==turn and before["status"]=="completed"
            if live:
                guard()
            claim=dict(First=first,Last=last,Evidence=evidence)
            assert bridge(home,"claim",claim)=="Claimed"
            assert bridge(home,"claim",claim)=="AlreadyUsed"
            env["SMQ_TEST_TOKEN"]=key
            cmd=[exe,"queue","--thread",tid,"--message","TEST_CONTINUE","--resume",
                 "--remote",url,"--remote-auth-token-env","SMQ_TEST_TOKEN"]
            if live:
                guard()
            result=subprocess.run(cmd,cwd=home,env=env,capture_output=True,timeout=18)
            print("queue exit",result.returncode,"stderr present",bool(result.stderr))
            assert result.returncode==0
            assert wait_for(lambda:any(first and cont for _,_,first,cont in seen)), "no continuation request"
            assert wait_for(lambda:latest(observer)["id"]!=turn and latest(observer)["status"]=="completed"), "no terminal continuation"
            time.sleep(.5)
            assert sum(cont for _,_,_,cont in seen)==1
            print("PASS: new completed turn on same thread, preserved context, one dispatch")
        finally:
            observer.close()
    finally:
        if server.poll() is None:
            server.terminate()
        server.wait(5)


if __name__=="__main__":
    if not __debug__:
        raise RuntimeError("Assertions required")
    live=sys.argv[1:]==["--next-reset"]
    exe=str(Path(sys.argv[1] if len(sys.argv)>1 and not live else shutil.which("codex")).resolve())
    if live:
        import os
        assert Path(exe)==(Path(os.environ["LOCALAPPDATA"])/"Programs/OpenAI/Codex/bin/codex.exe").resolve()
        assert not (Path.cwd()/".lab"/"cancel-window-test").exists()
    with TemporaryDirectory(prefix="tmp-",dir=Path.cwd()) as directory:
        with ThreadingHTTPServer(("127.0.0.1",0),Local) as http:
            threading.Thread(target=http.serve_forever,daemon=True).start()
            try:
                exercise(exe,Path(directory),http.server_port,live)
            finally:
                http.shutdown()

