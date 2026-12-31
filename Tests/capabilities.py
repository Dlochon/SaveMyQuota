"""Inventory only. Never call a queue, interrupt or account method."""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile

def inspect(binary):
    binary=Path(binary).resolve(strict=True)
    with tempfile.TemporaryDirectory(prefix='tmp-',dir=Path.cwd()) as root:
        clean={k:v for k,v in os.environ.items() if not k.upper().startswith(('CODEX','OPENAI','CHATGPT'))}
        clean['CODEX_HOME']=root
        def run(*args):
            return subprocess.run([binary,*args],cwd=root,env=clean,timeout=30,check=True,
                capture_output=True,text=True,creationflags=getattr(subprocess,'CREATE_NO_WINDOW',0)).stdout
        print(run('--version').strip())
        help_text=run('queue','--help')
        print('queue flags',sorted({word for word in help_text.split() if word.startswith('--')}))
        output=Path(root)/'schema'
        run('app-server','generate-json-schema','--out',str(output),'--experimental')
        spec=json.loads((output/'ClientRequest.json').read_text(encoding='utf-8'))
        methods=set()
        def walk(value):
            if isinstance(value,list):
                for x in value:walk(x)
            if isinstance(value,dict):
                field=value.get('properties',{}).get('method',{})
                methods.update(field.get('enum',[]))
                if 'const' in field:methods.add(field['const'])
                for x in value.values():walk(x)
        walk(spec)
        if 'turn/interrupt' not in methods:raise ValueError('unsupported schema')
        print('client methods',len(methods),sorted(m for m in methods if any(
            key in m.lower() for key in ('queue','cancel','steer','interrupt','dequeue','retract'))))

if __name__=='__main__':
    if not sys.argv[1:]:raise SystemExit('Pass the full path of each trusted Codex executable')
    for path in sys.argv[1:]:inspect(path)
