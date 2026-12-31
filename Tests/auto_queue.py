
from isolated import *
import tempfile
exe=str(Path(os.environ['LOCALAPPDATA'])/'Programs/OpenAI/Codex/bin/codex.exe')
with tempfile.TemporaryDirectory(dir=Path.cwd()) as d:
 h=Path(d)
 s=ThreadingHTTPServer(('127.0.0.1',0),Local)
 threading.Thread(target=s.serve_forever,daemon=True).start()
 release.set()
 s.checkpoint="因额度暂停，任务未完成。"
 (h/'fixture-only').touch()
 (h/"config.toml").write_text(f'''model_provider="reserve_local"
model="gpt-5.4"
sandbox_mode="read-only"
[model_providers.reserve_local]
name="isolated"
base_url="http://127.0.0.1:{s.server_port}/v1"
wire_api="responses"
requires_openai_auth=false
''')
 a,b=Server(exe,h),Server(exe,h)
 try:
  a.initialize();b.initialize()
  t=a.call('thread/start',cwd=d,sandbox='read-only')['thread']['id']

  other=b.call('thread/start',cwd=d,sandbox='read-only')['thread']['id']
  b.call('turn/start',threadId=other,input=[dict(type='text',text='DECOY_TASK')])
  turn=a.call('turn/start',threadId=t,input=[dict(type='text',text='TEST_ONE')])['turn']['id']
  time.sleep(1)
  driver=Path(__file__).resolve().parent/'bin/Release/net8.0/Tests.exe'
  subprocess.run([driver,'auto-fixture',exe,t],input=turn+'\n',text=True,cwd=d,env=environment(h),timeout=130,check=True)
  assert len(seen)==6 and sum(1 for r in seen if r[1])==1 and all(r[2] and not r[1] for r in seen[-3:]),seen
  print('3 continuations, original context, no decoy dispatch')
  # Queue without a writer using only this temporary profile. The second
  # app-server owns an unrelated thread and must not consume our message.
  a.close()
  delayed=subprocess.run([exe,'queue','--thread',t,'--message','TEST_CONTINUE'],
      cwd=d,env=environment(h),capture_output=True,timeout=12,check=True)
  assert t.encode() in delayed.stdout
  time.sleep(3)
  assert len(seen)==6,'unexpected consumption without owner'
  print('queue accepted with owner closed, no model request during 3 s')
  b.call('thread/resume',threadId=t,modelProvider='reserve_local',sandbox='read-only')
  for _ in range(40):
   if len(seen)>6:break
   time.sleep(.25)
  assert len(seen)==7 and seen[-1]==(False,False,True,True),seen
  print('one delayed dispatch after reopening original thread')
  a=Server(exe,h)
  a.initialize()
  start=len(seen)
  payload=[]
  for owner,label in [(a,'TEST_ONE'),(b,'TEST_CONTINUE')]:
   session=owner.call('thread/start',cwd=d,sandbox='read-only')['thread']['id']
   run=owner.call('turn/start',threadId=session,input=[dict(type='text',text=label)])['turn']['id']
   payload.extend([session,run])
  time.sleep(2)
  subprocess.run([driver,'batch-fixture',exe],input=chr(10).join(payload)+chr(10),text=True,cwd=d,env=environment(h),timeout=100,check=True)
  assert len(seen)==start+4 and sorted(seen[-2:])==[(False,False,False,True),(False,False,True,False)],seen
  print('batch resumed both original owners once, untouched decoy')
 finally:a.close();b.close();s.shutdown()
