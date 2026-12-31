"""Local smoke test for the read-only status command. No quota values logged."""
from pathlib import Path
import json, subprocess, sys
from datetime import datetime

app=Path(__file__).resolve().parents[1]/'dist/Status-portable/SaveMyQuota.Status.dll'

def run(*args):
    return subprocess.run(['dotnet',app,*args],capture_output=True,text=True,encoding='utf-8',
        timeout=40,creationflags=getattr(subprocess,'CREATE_NO_WINDOW',0))

if not __debug__:raise RuntimeError('Assertions required')
for args in (['--queue'],['--codex','relative'],['--codex','--help'],['--codex']):
    result=run(*args,'--json')
    assert result.returncode==2 and not result.stdout
    assert set(json.loads(result.stderr))=={'error'}
assert run('--help').returncode==0
print('invalid requests rejected')
if '--live' in sys.argv:
    result=run('--json')
    assert result.returncode in (0,4) and not result.stderr
    data=json.loads(result.stdout)
    assert set(data)=={'sampledUtc','windows','resetCards','firstExpiryUtc','incomplete'}
    assert data['incomplete']==(result.returncode==4)
    stamp=datetime.fromisoformat(data['sampledUtc'].replace('Z','+00:00'))
    assert data['windows']
    for row in data['windows']:
        assert set(row)=={'minutes','remainingPercent','resetUtc'}
        assert row['minutes'] in (300,10080) and 0<=row['remainingPercent']<=100
        assert datetime.fromisoformat(row['resetUtc'].replace('Z','+00:00'))>stamp
    print('live output schema, values, reset times and privacy allowlist passed')
