"""Serve the visual test library on loopback for one clean Android emulator via adb reverse."""
from pathlib import Path
import json,time
folder=Path(__file__).resolve().parent
exec((folder/'visual.py').read_text('utf8').split('# Loopback fixtures')[0])
bridge=ROOT/'.tools'/'android-fixture.json'
stop=bridge.with_suffix('.stop')
if bridge.exists() or stop.exists():raise RuntimeError('Fixture path in use')
code=(folder/'local.py').read_text('utf8')
code=code[:code.index('    file=path/')]+"""    file=prepare(path)
"""+code[code.index('    opts=dict'):]
code=code.replace("if rows and rows[0]","if len(rows)==len(titles) and rows[0]").replace('?name=Luma&','?name=%E7%94%B5%E5%BD%B1%E9%A6%86&')
code=code[:code.index('            test=sp.run')]+'''            seed(api("Items?Recursive=true&IncludeItemTypes=Movie",auth=True)["Items"])
            print("test server",port,flush=True)
            bridge.write_text(json.dumps(dict(port=port,user='LumaSmoke',password=password)),encoding="utf8")
            for _ in range(2400):
                if stop.exists():break
                time.sleep(1)
'''+code[code.index('        finally:'):]
try:exec(compile(code,'android-test','exec'))
finally:
    bridge.unlink(missing_ok=True)
    stop.unlink(missing_ok=True)
