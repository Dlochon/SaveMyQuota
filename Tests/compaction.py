"""Compaction regression using official Codex binaries, scripted loopback responses and a fresh home."""
import json
import queue
import shutil
import sys
import subprocess
import os
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from tempfile import TemporaryDirectory
import isolated


class Script(BaseHTTPRequestHandler):
    def log_message(self,*args):
        pass

    def do_POST(self):
        if self.path!="/v1/responses" or self.headers.get("Authorization"):
            self.send_error(404)
            return
        body=self.rfile.read(int(self.headers["Content-Length"]))
        self.server.delivery.append((b"INITIAL_MARKER" in body,b"SMQ_SOFT_CHECKPOINT" in body,isolated.wrap in body))
        server=self.server
        n=server.index
        server.index+=1
        if n>=4:
            self.send_error(400)
            return
        done=threading.Event()
        server.requests.put(done)
        if not done.wait(25):
            return
        if server.automatic and (n==0 or n==2 and '--post' in sys.argv):
            item=dict(type="function_call",id="fc_1",name="view_image",call_id="call_1",
                      arguments=json.dumps(dict(path="pixel.png")),status="completed")
            initial=dict(item,arguments="")
            if n==2:
                item.update(id="fc_2",call_id="call_2")
                initial.update(id="fc_2",call_id="call_2")
            tokens=75000 if n==0 else 20
        else:
            item=dict(type="message",id="msg_"+str(n),role="assistant",status="completed",
                      content=[dict(type="output_text",text="local checkpoint",annotations=[])])
            initial=dict(item,content=[])
            tokens=15
        response=dict(id="resp_"+str(n),object="response",output=[item],status="completed",
                      usage=dict(input_tokens=tokens,output_tokens=5,total_tokens=tokens+5))
        events=[dict(type="response.created",response=dict(id=response["id"],status="in_progress")),
                dict(type="response.output_item.added",output_index=0,item=initial),
                dict(type="response.output_item.done",output_index=0,item=item),
                dict(type="response.completed",response=response)]
        try:
            self.send_response(200)
            self.send_header("Content-Type","text/event-stream")
            self.end_headers()
            for event in events:
                self.wfile.write(("data: "+json.dumps(event)+"\n\n").encode())
        except ConnectionError:
            pass


class Owner(isolated.Server):
    def read(self):
        self.events=[]
        for line in self.p.stdout:
            data=json.loads(line)
            m=data.get("method","")
            if "id" in data and m: print("pending",m,flush=True)
            p=data.get("params",{})
            if m in ("turn/started","turn/completed","thread/compacted","item/completed","item/started"):
                self.events.append((m,p.get("item",{}).get("type"),p.get("turnId") or p.get("turn",{}).get("id")))
            self.lines.put(data)


def run(exe,home,server,auto):
    (home/"config.toml").write_text(f"""model_provider="reserve_local"
model="gpt-5.4"
model_auto_compact_token_limit=40000
sandbox_mode="read-only"
[model_providers.reserve_local]
name="isolated"
base_url="http://127.0.0.1:{server.server_port}/v1"
wire_api="responses"
requires_openai_auth=false
request_max_retries=0
stream_max_retries=0
""",encoding="utf8")
    server.index=0
    server.delivery=[]
    server.automatic=auto
    server.requests=queue.Queue()
    hook=None
    if auto and "--hook" in sys.argv:
        build=os.environ.get("SMQ_BUILD","CodexReserve")
        base=Path(__file__).resolve().parents[1]/"dist"
        assert Path(build).name==build and build not in (".","..")
        shutil.copytree(base/build,home/"copy")
        environment=isolated.environment(home)
        environment["SMQ_POST_FIXTURE"]="1" if "--post" in sys.argv else "0"
        hook=subprocess.Popen([isolated.test_driver,"compact-fixture",exe],cwd=home,
                              env=environment,stdin=-1,stdout=-1,text=True)
        assert hook.stdout.readline().strip()=="fixture ready"
    a=Owner(exe,home)
    b=isolated.Server(exe,home)
    try:
        a.initialize()
        b.initialize()
        work=home/"work"
        work.mkdir()
        import base64
        (work/"pixel.png").write_bytes(base64.b64decode("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII="))
        tid=a.call("thread/start",modelProvider="reserve_local",cwd=str(work),
                   sandbox="read-only")["thread"]["id"]
        def start():
            return a.call("turn/start",threadId=tid,input=[dict(type="text",text="loopback INITIAL_MARKER")])["turn"]["id"]
        first=start()
        def rows(client):
            return client.call("thread/turns/list",threadId=tid,limit=3,itemsView="notLoaded",sortDirection="desc")["data"]
        def state(label):
            def describe(client):
                return [(r["id"]==first,r["status"],r.get("completedAt") is not None,
                         r.get("durationMs") is not None) for r in rows(client)]
            holder,other=describe(a),describe(b)
            print(label,"owner",holder,"observer",other,flush=True)
            return holder,other
        def wait_end(turn):
            for _ in range(50):
                if rows(a)[0]["status"]=="completed" and (tid,turn,"completed") in a.finished:
                    return
                time.sleep(.1)
            raise AssertionError("no owner completion")
        def hold(label):
            done=server.requests.get(timeout=15)
            snapshot=state(label)
            return done,snapshot
        with isolated.verifier(exe,home,tid,first) as read:
            done,initial=hold("before")
            assert initial[0][0][:2]==(True,"inProgress")
            assert read() in ("Unknown/Waiting","Running/Waiting")
            done.set()
            if not auto:
                wait_end(first)
                state("ordinary end")
                a.call("thread/compact/start",threadId=tid)
            done,during=hold("compacting")
            verdict=read()
            assert verdict in (("Unknown/Waiting","Running/Waiting") if auto else ("Changed/Changed",))
            print("during verification",verdict,flush=True)
            if auto and "--steer" in sys.argv:
                accepted=a.call("turn/steer",threadId=tid,expectedTurnId=first,
                                input=[dict(type="text",text="SMQ_SOFT_CHECKPOINT")])
                assert accepted["turnId"]==first
            done.set()
            if auto:
                done,resumed=hold("continuing")
                assert read() in ("Unknown/Waiting","Running/Waiting")
                print("initial/steer/hook markers in successive requests",server.delivery,flush=True)
                if "--steer" in sys.argv:
                    assert server.delivery[2][1]
                done.set()
                if "--post" in sys.argv:
                    done,following=hold("after follow-up")
                    assert following[0][0][:2]==(True,"inProgress")
                    assert server.delivery[3][2], "no reminder after compaction"
                    print("follow-up reached model after next tool")
                    done.set()
                wait_end(first)
            else:
                wait_end(rows(a)[0]["id"])
            end=state("after")
            assert read()==("Completed/Waiting" if auto else "Changed/Changed")
            time.sleep(2.15)
            terminal=read()
            print("rechecked",terminal,flush=True)
            events=[(m,name,key==first) for m,name,key in a.events]
            print("events",events,flush=True)
            if hook:
                print("finish",file=hook.stdin,flush=True)
                receipt=hook.stdout.readline().strip()
                print(receipt)
                assert receipt==("receipts 2" if "--post" in sys.argv else "receipts 1")
                if "--post" in sys.argv:
                    signal=hook.stdout.readline().strip()
                    print("PostCompact",signal)
                    assert signal=="matched auto"
                assert server.delivery[1][2], "hook context absent at compaction"
                print("hook verbatim after summary:",server.delivery[2][2])
            assert any(m=="item/completed" and name=="contextCompaction" for m,name,_ in events)
            if auto:
                assert during[0][0][:2]==resumed[0][0][:2]==(True,"inProgress")
                assert terminal=="Completed/Completed"
            else:
                assert not end[0][0][0]
                assert terminal=="Changed/Changed"
    finally:
        a.close()
        b.close()
        if hook:
            hook.stdin.close()
            hook.wait(8)


if __name__=="__main__":
    if not __debug__:
        raise RuntimeError("Assertions required")
    isolated.test_driver=Path(__file__).resolve().parent/"bin/Release/net8.0/Tests.exe"
    if "--post" in sys.argv and "--hook" not in sys.argv:
        raise SystemExit("--post requires --hook")
    paths=[x for x in sys.argv[1:] if x not in ("--steer","--hook","--post")]
    exe=str(Path(paths[0] if paths else shutil.which("codex")).resolve())
    for automatic in [True,False]:
        print("auto" if automatic else "manual",flush=True)
        with TemporaryDirectory(prefix="tmp-",dir=Path.cwd()) as directory:
            with ThreadingHTTPServer(("127.0.0.1",0),Script) as server:
                threading.Thread(target=server.serve_forever,daemon=True).start()
                try:
                    run(exe,Path(directory),server,automatic)
                finally:
                    server.shutdown()
