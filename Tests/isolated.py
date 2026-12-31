"""Run two real Codex App Servers in a temporary home against loopback-only scripted SSE.
No real models, credentials, trusted hooks, pre-existing threads or account requests.
"""
import json
import os
import queue
import shutil
import subprocess
import sys
import uuid
import threading
import time
from contextlib import contextmanager
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

started = threading.Event()
release = threading.Event()
seen = []
wrap = b"Save My Quota: the configured remaining quota threshold"

class Local(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def do_POST(self):
        if self.path != '/v1/responses' or self.headers.get("Authorization"):
            self.send_error(404)
            return
        body = self.rfile.read(int(self.headers.get("Content-Length", "0")))
        seen.append((wrap in body, b"DECOY_TASK" in body, b"TEST_ONE" in body, b"TEST_CONTINUE" in body))
        started.set()
        release.wait(30)
        msg = dict(type='message', role='assistant', id='msg_test', status='completed',
                   content=[dict(type='output_text', text=getattr(self.server,'checkpoint','fixture checkpoint'), annotations=[])])
        response = dict(id='resp_test', object='response', status='completed', output=[msg],
                        usage=dict(input_tokens=5, output_tokens=2, total_tokens=7))
        events = [
            dict(type='response.created', response=dict(id='resp_test',status='in_progress')),
            dict(type='response.output_item.added', output_index=0, item=dict(msg,content=[])),
            dict(type='response.output_item.done', output_index=0, item=msg),
            dict(type='response.completed', response=response)]
        try:
            self.send_response(200)
            self.send_header("Content-Type","text/event-stream")
            self.end_headers()
            for data in events:
                self.wfile.write(("data: "+json.dumps(data)+"\n\n").encode())
        except ConnectionError:
            pass  # Expected when interrupting the synthetic turn.

def environment(home):
    env = {k:v for k,v in os.environ.items() if not k.upper().startswith(("OPENAI","CODEX","AZURE","CHATGPT"))}
    env.update(CODEX_HOME=str(home), NO_PROXY="127.0.0.1")
    return env

@contextmanager
def verifier(exe,home,tid,turn):
    p = subprocess.Popen([str(test_driver),"observe-fixture",exe],cwd=home,env=environment(home),
                         stdin=-1,stdout=-1,text=True)
    try:
        print(json.dumps(dict(Thread=tid, Turn=turn)),file=p.stdin,flush=True)
        def read(operation="read"):
            print(operation,file=p.stdin,flush=True)
            return p.stdout.readline().strip()
        yield read
    finally:
        p.stdin.close()
        try:
            p.wait(6)
        except subprocess.TimeoutExpired:
            p.kill()
            p.wait()
        assert p.returncode == 0

class Server:
    def __init__(self, exe, home):
        self.p = subprocess.Popen([exe,"app-server","--stdio"],cwd=home,env=environment(home),stdin=-1,stdout=-1,stderr=subprocess.DEVNULL)
        self.lines = queue.Queue()
        self.idx = 0
        self.finished = set()
        threading.Thread(target=self.read,daemon=True).start()

    def read(self):
        for line in self.p.stdout:
            self.lines.put(json.loads(line))

    def initialize(self):
        self.call("initialize",clientInfo=dict(name="reserve_isolated",version="0.1.0"))
        self.p.stdin.write(b'{"method":"initialized","params":{}}\n')
        self.p.stdin.flush()

    def call(self,method,**params):
        self.idx += 1
        self.p.stdin.write(json.dumps(dict(id=self.idx,method=method,params=params)).encode()+b"\n")
        self.p.stdin.flush()
        while True:
            d=self.lines.get(timeout=12)
            if d.get("method") == "turn/completed":
                event = d["params"]
                self.finished.add((event["threadId"],event["turn"]["id"],event["turn"]["status"]))
            if d.get("id")==self.idx and "method" not in d:
                if 'error' in d:
                    raise ValueError(method,d["error"]["code"],d["error"]["message"][:120])
                return d["result"]

    def close(self):
        self.p.stdin.close()
        try:
            self.p.wait(4)
        except subprocess.TimeoutExpired:
            self.p.kill()
            self.p.wait()

def run(exe,home,port,with_form):
    (home/"config.toml").write_text(f'''model_provider = "reserve_local"
model = "gpt-5.4"
[model_providers.reserve_local]
name = "isolated"
base_url = "http://127.0.0.1:{port}/v1"
wire_api = "responses"
requires_openai_auth = false
request_max_retries = 0
stream_max_retries = 0
''',encoding="utf8")
    app = test_driver.parents[4] / "dist" / os.environ.get("SMQ_BUILD","CodexReserve") / "CodexReserve.exe"
    (home/"hooks.json").write_bytes(subprocess.check_output([str(app),"sample"],cwd=home))
    a,b = Server(exe,home), Server(exe,home)
    lab=None
    try:
        a.initialize()
        b.initialize()
        listed = a.call("hooks/list",cwds=[str(home)])["data"][0]
        assert not listed["errors"] and any(h["eventName"]=="postToolUse" and h["enabled"]
            and h["trustStatus"]=="untrusted" for h in listed["hooks"])
        print("isolated hook discovered, trust not granted")
        tid=a.call("thread/start",modelProvider="reserve_local",sandbox="read-only",cwd=str(home))["thread"]["id"]
        def send(text):
            return a.call("turn/start",threadId=tid,input=[dict(type="text",text=text)])["turn"]["id"]
        turn=send("TEST_ONE")
        if not started.wait(6):
            raise RuntimeError("fixture did not receive initial request")
        def status(observer):
            try:
                turns=observer.call("thread/turns/list",threadId=tid,limit=2,itemsView="notLoaded")["data"]
                return next((t["status"] for t in turns if t["id"]==turn and not t["items"]),"missing")
            except ValueError as e:
                return str(e)
        print("while held: owner",status(a),"observer",status(b))
        other=a.call("thread/start",modelProvider="reserve_local",sandbox="read-only",cwd=str(home))["thread"]["id"]
        second=a.call("turn/start",threadId=other,input=[dict(type="text",text="DECOY_TASK")])["turn"]["id"]
        assert second != turn
        def simulate(remaining):
            return subprocess.check_output([str(test_driver),"simulate",str(remaining)],cwd=home).decode().strip()
        assert not simulate(16)
        if with_form:
            # Simulate the lifecycle boundary without granting trust. App Server
            # still owns the real turns. Only this test adapter uses turn/steer.
            shutil.copytree(app.parent,home/"copy")
            harness = test_driver.parents[4] / "WinLab/bin/Release/net8.0-windows/WinLab.exe"
            lab = subprocess.Popen([str(harness),exe],cwd=home,env=dict(environment(home),SMQ_DISCUSSION="1" if "--discussion" in sys.argv else "0"),stdin=-1,stdout=-1,text=True)
            print(json.dumps(dict(Thread=tid,Turn=turn)),file=lab.stdin,flush=True)
            def ask(line):
                print(line,file=lab.stdin,flush=True)
                reply=lab.stdout.readline()
                assert reply, "tray harness disconnected"
                return reply.strip()
            def hook(session,active,left,command="echo harmless"):
                return ask(json.dumps(dict(remaining=left,event=dict(session_id=session,turn_id=active,
                    hook_event_name="PostToolUse",tool_input=dict(command=command),tool_response="must not be echoed"))))
            if "--challenge" in sys.argv:
                challenge=json.loads(ask("arm"))
                assert not hook(other,second,65)
                command="Write-Output '"+challenge["Prompt"].split("'")[1]+"'"
                message=json.loads(hook(tid,turn,65,command))["hookSpecificOutput"]["additionalContext"]
                assert challenge["Expected"] in message and challenge["Expected"] not in challenge["Prompt"]
                assert not hook(tid,turn,65,command)
                print("one-shot challenge matched, expected marker delivered only through hook")
            else:
                assert not hook(tid,turn,16)
                assert ask("pick")=="picked"
                assert not hook(other,second,16)
                assert ask("save")=="saved"
                assert not hook(other,second,15)
                message=json.loads(hook(tid,turn,15))["hookSpecificOutput"]["additionalContext"]
                assert message==simulate(15)
                assert not hook(tid,turn,15)
            assert ask("waiting")=="verified"
            print("tray and copied hook: filtered decoy and duplicate, correct output receipt")
            if "--challenge" not in sys.argv and "--post" in sys.argv:
                def signal(session,active,trigger):
                    return ask(json.dumps(dict(remaining=15,event=dict(session_id=session,turn_id=active,
                        hook_event_name="PostCompact",trigger=trigger))))
                assert not signal(tid,turn,"manual")
                assert not signal(other,second,"auto")
                assert not hook(tid,turn,15)
                assert not signal(tid,turn,"auto")
                assert not signal(tid,turn,"auto")
                assert json.loads(hook(tid,turn,15))["hookSpecificOutput"]["additionalContext"]==message
                assert not signal(tid,turn,"auto")
                assert not hook(tid,turn,15)
                print("tray: automatic compaction repeated exactly once, manual and decoy ignored")
        else:
            message=simulate(15)
        assert message.encode().startswith(wrap)
        params=dict(threadId=tid,expectedTurnId=turn,input=[dict(type="text",text=message)])
        try:
            a.call("turn/steer",**dict(params,expectedTurnId=second))
            raise AssertionError("accepted mismatched turn")
        except ValueError:
            print("owner rejected mismatched turn")
        try:
            b.call("turn/steer",**params)
            print("observer accepted")
        except ValueError as e:
            print("observer refused",e.args[:2])
            a.call("turn/steer",**params)
            print("owner accepted")
        with verifier(exe,home,tid,turn) as read:
            held=read()
            assert held in ("Unknown/Waiting","Running/Waiting"), held
            release.set()
            for _ in range(30):
                time.sleep(.2)
                if status(a)=="completed" and (tid,turn,"completed") in a.finished and (other,second,"completed") in a.finished:
                    break
            first=read()
            # Same turn ID, two user messages. The ordinary completion verifier and
            # the stricter continuation check should reach different conclusions.
            steered=read("steer-check")
            counts=[]
            for view in ("summary","full"):
                latest=b.call("thread/turns/list",threadId=tid,limit=1,itemsView=view)["data"][0]
                counts.append(sum(i["type"]=="userMessage" for i in latest["items"]))
            print("same-turn user message counts (summary/full)",counts)
            assert counts[1]==2,counts
            assert steered=="Changed",steered
            print("same-turn user input cancels automatic continuation")
            early="--quick" in sys.argv
            if early:
                quick=send("Progress only, please stay paused.")
                for _ in range(40):
                    time.sleep(.1)
                    a.call("thread/turns/list",threadId=tid,limit=1,itemsView="notLoaded")
                    if (tid,quick,"completed") in a.finished:
                        break
                assert (tid,quick,"completed") in a.finished
                print("quick question finished during initial verification")
            assert first=="Completed/Waiting", first
            time.sleep(2.1)
            last=read()
            assert last==("Changed/Changed" if early else "Completed/Completed"), last
            print("verified by production observer",held,first,last)
        assert (tid,turn,"completed") in a.finished and (other,second,"completed") in a.finished
        assert status(a)=="completed" and any(w and first for w,_,first,_ in seen)
        assert any(decoy for _,decoy,_,_ in seen) and not any(w and decoy for w,decoy,_,_ in seen)
        print("after release: owner",status(a),"observer",status(b),"target only, both terminal events verified")
        if lab:
            assert ask("completed")=="verified"
            print("tray: exact session and turn completion confirmed")
        a.close()
        resumed=b.call("thread/resume",threadId=tid,modelProvider="reserve_local",sandbox="read-only")
        assert resumed["thread"]["id"] == tid
        a,b=b,a
        check_in=lab is not None and "--challenge" not in sys.argv
        if check_in and "--discussion" in sys.argv:
            prompts=["Progress report only, stay paused.", "Also retain the original tests. Stay paused."]
            for prompt in prompts[1 if early else 0:]:
                turn=send(prompt)
                for _ in range(40):
                    time.sleep(.15)
                    if status(a)=="completed":
                        break
                assert status(a)=="completed" and (tid,turn,"completed") in a.finished
            print("two intervening discussion turns completed")
        if check_in:
            started.clear()
            release.clear()
        turn=send("TEST_CONTINUE")
        if check_in:
            assert started.wait(6)
            assert ask("claim")=="claimed"
            print("desktop check: original checkpoint, two quota samples, one claim")
            release.set()
        for _ in range(30):
            time.sleep(.2)
            if status(a)=="completed":
                break
        print("new turn on resumed thread",status(a))
        assert status(a)=="completed" and any(first and cont for _,_,first,cont in seen)
        # Test-only control: hold a new fake request until an actual interrupt is observed.
        started.clear()
        release.clear()
        turn=send("TEST_INTERRUPT")
        assert started.wait(5)
        with verifier(exe,home,tid,turn) as read:
            held=read()
            assert held in ("Unknown/Waiting","Running/Waiting"), held
            # Check whether a separate official server can interrupt a turn
            # owned elsewhere. Targets are created here under the temporary home.
            observer=Server(exe,home)
            try:
                observer.initialize()
                print("observer before interrupt",status(observer))
                try:
                    observer.call("turn/interrupt",threadId=tid,turnId=turn)
                    print("observer RPC accepted; verifying owner")
                except ValueError as err:
                    print("observer interrupt refused",err.args[:2])
                for _ in range(10):
                    time.sleep(.15)
                    if status(a)=="interrupted" and (tid,turn,"interrupted") in a.finished:
                        break
                if (tid,turn,"interrupted") in a.finished:
                    print("observer interruption verified by owner")
                else:
                    assert status(a)=="inProgress"
                    print("owner still running; interrupting via owner")
                    a.call("turn/interrupt",threadId=tid,turnId=turn)
            finally:
                observer.close()
            for _ in range(30):
                time.sleep(.1)
                if status(a)=="interrupted" and (tid,turn,"interrupted") in a.finished:
                    break
            first=read()
            time.sleep(2.1)
            last=read()
            print("real interrupt via production observer",held,first,last)
            assert last in ("Interrupted/Interrupted","Unknown/Waiting"), last
        assert not release.is_set() and (tid,turn,"interrupted") in a.finished
        print("interruption verified by owner event during held request")
        release.set()
        turn=send("TEST_AFTER_INTERRUPT")
        for _ in range(30):
            time.sleep(.1)
            if status(a)=="completed":
                break
        assert status(a)=="completed"
        print("continued after interruption")
    finally:
        release.set()
        if lab:
            lab.stdin.close()
            try:
                lab.wait(8)
            except subprocess.TimeoutExpired:
                lab.kill()
                lab.wait()
        a.close()
        b.close()

if __name__=="__main__":
    test_driver = Path(__file__).resolve().parent / "bin/Release/net8.0/Tests.exe"
    assert test_driver.is_file(), "build Tests in Release first"
    if not __debug__:
        raise RuntimeError("Assertions required")
    if "--quick" in sys.argv and "--discussion" not in sys.argv:
        raise SystemExit("--quick requires --discussion")
    paths=[x for x in sys.argv[1:] if x not in ("--tray","--challenge","--post","--discussion","--quick")]
    exe = str(Path(paths[0] if paths else shutil.which("codex")).resolve())
    tmp = Path.cwd() / ("tmp-" + uuid.uuid4().hex)
    tmp.mkdir()
    with ThreadingHTTPServer(("127.0.0.1",0),Local) as http:
        threading.Thread(target=http.serve_forever,daemon=True).start()
        try:
            run(exe,Path(tmp),http.server_port,"--tray" in sys.argv or "--challenge" in sys.argv or "--post" in sys.argv or "--discussion" in sys.argv)
        finally:
            http.shutdown()
            shutil.rmtree(tmp)



