"""Two independent local owners, one child, loopback model and an isolated test hook."""
import base64, hashlib, json, os, shutil, subprocess, sys, tempfile, threading, time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from isolated import Server, environment, wrap

def tag(value):
    return hashlib.sha256(value.encode()).hexdigest()[:10].upper()

class Script(BaseHTTPRequestHandler):
    def log_message(self,*args): pass
    def do_POST(self):
        if self.path!='/v1/responses' or self.headers.get('Authorization'):
            self.send_error(400)
            return
        body=self.rfile.read(int(self.headers['Content-Length']))
        data=json.loads(body)
        who='child' if b'CHILD_PROBE' in body and b'PARENT_PROBE' not in body else 'other' if b'OTHER_PROBE' in body else 'parent'
        n=len(self.server.calls[who])
        if self.server.stages and n==1:
            self.server.barrier.wait(15)
        self.server.calls[who].append(wrap in body)
        self.server.urgent[who].append("额度已降至第二档" in json.dumps(data,ensure_ascii=False) or b"Second quota reminder" in body)
        print(who,n,wrap in body,flush=True)
        if n==1 and who=='parent':self.server.agent=json.loads(data['input'][-1]['output'])['agent_id']
        if n>3:
            self.send_error(400)
            return
        if not n and who=='parent':
            name='spawn_agent'
            args=dict(message='CHILD_PROBE')
        else:
            name='view_image'
            args=dict(path='pixel.png')
        if n<2:
            item=dict(type='function_call',id='fc_'+str(n),name=name,call_id='call_'+str(n),
                      arguments=json.dumps(args),status='completed')
            if name=='spawn_agent':item['namespace']='multi_agent_v1'
            initial=dict(item,arguments='')
        else:
            if who=='parent':self.server.child.wait(8)
            item=dict(type='message',id='msg_test',role='assistant',status='completed',
                      content=[dict(type='output_text',text='done',annotations=[])])
            initial=dict(item,content=[])
        response=dict(id='resp_'+str(n),object='response',output=[item],status='completed',
                      usage=dict(input_tokens=15,output_tokens=5,total_tokens=20))
        self.send_response(200)
        self.send_header('Content-Type','text/event-stream')
        self.end_headers()
        for event in [dict(type='response.created',response=dict(id=response['id'],status='in_progress')),
                      dict(type='response.output_item.added',output_index=0,item=initial),
                      dict(type='response.output_item.done',output_index=0,item=item),
                      dict(type='response.completed',response=response)]:
            self.wfile.write(('data: '+json.dumps(event)+'\n\n').encode())
        if who=='child' and n==2:self.server.child.set()

def run(exe,h,s):
    s.calls={k:[] for k in ('parent','child','other')}
    s.child=threading.Event()
    s.stages='--weekly-stages' in sys.argv
    s.urgent={k:[] for k in s.calls}
    (h/'fixture-only').touch()
    (h/'pixel.png').write_bytes(base64.b64decode('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII='))
    (h/'config.toml').write_text(f"""model_provider="reserve_local"
model="gpt-5.4"
sandbox_mode="read-only"
[features]
multi_agent=true
[model_providers.reserve_local]
name="isolated"
base_url="http://127.0.0.1:{s.server_port}/v1"
wire_api="responses"
requires_openai_auth=false
request_max_retries=0
stream_max_retries=0
""")
    driver=Path(__file__).resolve().parent/'bin/Release/net8.0/Tests.exe'
    probe='--probe' in sys.argv
    if probe:
        shutil.copytree(driver.parent,h/'copy')
        shutil.copyfile(driver,h/'copy/CodexReserve.exe')
        command=[driver,'compact-fixture',exe]
    else:
        root=Path(__file__).resolve().parents[1]
        shutil.copytree(root/'dist/WindowPreview',h/'copy')
        command=[root/'WinLab/bin/Release/net8.0-windows/WinLab.exe','family',exe]
    env=environment(h)
    if s.stages:
        assert not probe
        env['SMQ_WEEKLY_STAGES']='1'
    with subprocess.Popen(command,creationflags=subprocess.CREATE_NO_WINDOW,cwd=h,env=env,stdin=-1,stdout=-1,text=True) as fixture:
        assert fixture.stdout.readline().strip()=='fixture ready'
        def lower():
            print('second',file=fixture.stdin,flush=True)
            assert fixture.stdout.readline().strip()=='second ready'
        s.barrier=threading.Barrier(3,action=lower)
        second=next((arg.split('=',1)[1] for arg in sys.argv if arg.startswith('--other=')),exe)
        a,b=Server(exe,h),Server(second,h)
        try:
            targets=[]
            specific='--selected' in sys.argv
            for owner,label in [(a,'parent'),(b,'other')]:
                owner.initialize()
                tid=owner.call('thread/start',cwd=str(h),sandbox='read-only')['thread']['id']
                if owner==a:
                    parent=tid
                    print(parent if specific else 'all',file=fixture.stdin,flush=True)
                    assert fixture.stdout.readline().strip()=='armed'
                turn=owner.call('turn/start',threadId=tid,input=[dict(type='text',text=label.upper()+'_PROBE')])['turn']['id']
                if owner==a or not specific:targets.append(dict(Thread=tid,Turn=turn))
            for _ in range(100):
                if len(s.calls['parent'])>=3 and len(s.calls['other'])>=3 and s.child.is_set():break
                time.sleep(.15)
            time.sleep(.5)
            rows=[json.loads(p.read_text()) for p in h.glob('*.probe')]
            child=b.call('thread/turns/list',threadId=s.agent,limit=1,itemsView='notLoaded')['data'][0]
            assert child['status']=='completed'
            targets.append(dict(Thread=s.agent,Turn=child['id']))
            if probe:
                assert len(rows)==6
                assert sum(r['agent']==tag(s.agent) and r['session']==tag(parent) and r['turn']==tag(child['id']) for r in rows)==2
            print('finish',json.dumps(targets),sep='\n',file=fixture.stdin,flush=True)
            assert fixture.stdout.readline().strip()=='receipts '+str(len(targets))
            for task,calls in s.calls.items():
                # Child completion may generate one more parent request.
                assert len(calls) in ((3,4) if task=='parent' else (3,)),s.calls
                assert calls==[False]+[not specific or task!='other']*(len(calls)-1),s.calls
                urgent=s.urgent[task]
                assert urgent==[False,False]+[s.stages and (not specific or task!='other')]*(len(calls)-2),s.urgent
            if s.stages:print('weekly-only stage 1 then stage 2')
            print('selected' if specific else 'global', 'two owners + child', 'exact receipts, no child grant' if probe else 'confirmed production verdicts')
        finally:
            a.close()
            b.close()

if __name__=='__main__':
    if not __debug__:raise RuntimeError('assertions required')
    exe=next((arg for arg in sys.argv[1:] if not arg.startswith('--')),shutil.which('codex'))
    with tempfile.TemporaryDirectory(prefix='tmp-',dir=Path.cwd()) as d,ThreadingHTTPServer(('127.0.0.1',0),Script) as server:
        threading.Thread(target=server.serve_forever,daemon=True).start()
        try:run(exe,Path(d),server)
        finally:server.shutdown()
