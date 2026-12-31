"""Check queue ownership and cancellation against disposable loopback-only threads."""
from isolated import Server, Local, ThreadingHTTPServer, environment, release, seen
from pathlib import Path
import tempfile, uuid, time, sys, threading, shutil, subprocess

class Observer(Server):
    def initialize(self):
        self.call('initialize',clientInfo=dict(name='quota_fixture',version='0.1.0'),capabilities=dict(experimentalApi=True))
        self.p.stdin.write(b'{"method":"initialized","params":{}}\n')
        self.p.stdin.flush()

def verify(exe,h,port):
    (h/'config.toml').write_text(f"""model_provider="reserve_local"
model="gpt-5.4"
sandbox_mode="read-only"
[model_providers.reserve_local]
name="isolated"
base_url="http://127.0.0.1:{port}/v1"
wire_api="responses"
requires_openai_auth=false
request_max_retries=0
""")
    owner=Server(exe,h)
    observer=Observer(exe,h)
    try:
        owner.initialize()
        observer.initialize()
        tid=owner.call('thread/start',cwd=str(h),sandbox='read-only')['thread']['id']
        owner.call('turn/start',threadId=tid,input=[dict(type='text',text='TEST_ONE')])
        for _ in range(60):
            time.sleep(.1)
            rows=owner.call('thread/turns/list',threadId=tid,limit=1,itemsView='notLoaded')['data']
            if rows and rows[0]['status']=='completed':break
        assert rows[0]['status']=='completed'
        owner.close()
        def queued():
            return observer.call('thread/queue/list',threadId=tid)['data']
        assert not queued()
        subprocess.run([exe,'queue','--thread',tid,'--message','USER_PENDING'],check=True,cwd=h,
                       capture_output=True,timeout=12,env=environment(h))
        user=queued()
        assert len(user)==1 and user[0]['input'][0]['text']=='USER_PENDING'
        mine=str(uuid.uuid4())
        ours=observer.call('thread/queue/add',threadId=tid,clientUserMessageId=mine,
            input=[dict(type='text',text='TEST_CONTINUE')])['queuedSubmission']
        assert ours['clientUserMessageId']==mine and ours['id']!=user[0]['id']
        assert queued()==user+[ours]
        def remove():
            return observer.call('thread/queue/delete',threadId=tid,queuedSubmissionId=ours['id'])['deleted']
        assert remove() and queued()==user
        print('exact pending ID removed; unrelated CLI entry unchanged',flush=True)
        assert not remove() and queued()==user
        # Before consuming anything, check whether editing preserves the identifiers.
        edited=observer.call('thread/queue/update',threadId=tid,queuedSubmissionId=user[0]['id'],
            input=[dict(type='text',text='EDITED_USER_PENDING')])['queuedSubmission']
        assert queued()==[edited] and edited['input'][0]['text']=='EDITED_USER_PENDING'
        print('edit retains submission id:',edited['id']==user[0]['id'],
              'client id:',edited['clientUserMessageId']==user[0]['clientUserMessageId'])
        observer.call('thread/resume',threadId=tid,modelProvider='reserve_local',sandbox='read-only')
        for _ in range(50):
            time.sleep(.2)
            if len(seen)>1:break
        assert len(seen)==2 and not seen[-1][-1] and seen[-1][2],seen
        assert not queued()
        assert not observer.call('thread/queue/delete',threadId=tid,queuedSubmissionId=edited['id'])['deleted']
        print('reopen consumed only the retained message; consumed item cannot be recalled',flush=True)
    finally:
        owner.close()
        observer.close()

if __name__=='__main__':
    if not __debug__:raise RuntimeError('assertions required')
    release.set()
    with tempfile.TemporaryDirectory(prefix='tmp-',dir=Path.cwd()) as d,ThreadingHTTPServer(('127.0.0.1',0),Local) as server:
        threading.Thread(target=server.serve_forever,daemon=True).start()
        try:verify(sys.argv[1] if len(sys.argv)>1 else shutil.which('codex'),Path(d),server.server_port)
        finally:server.shutdown()
