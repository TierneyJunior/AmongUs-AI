"""Build from the verified beta.4 play ZIP and the -DropIn host binary."""
from pathlib import Path
import hashlib
import sys
import zipfile

source, plugin, dest = map(Path, sys.argv[1:])
here = Path(__file__).parent
if hashlib.sha256(source.read_bytes()).hexdigest() != 'a8bffa09fd49a3f106448c81344ecf8677a28899ec4feaa698c5cfc68c8423b0':
    raise ValueError('Expected the original published beta.4 play ZIP')
with zipfile.ZipFile(source) as base, zipfile.ZipFile(dest, 'x', zipfile.ZIP_DEFLATED) as out:
    out.write(plugin, 'BepInEx/plugins/EHRAI.PrivateHost.dll')
    for name in ['attach.py','Read me.txt','Setup.cmd']:
        data = (here/name).read_bytes()
        if name.endswith('.cmd'):
            data = data.replace(b'\r\n', b'\n').replace(b'\n', b'\r\n')
        out.writestr('EHR-AI/'+name, data)
    for item in base.namelist():
        out.writestr('EHR-AI/Runtime/'+item, base.read(item))
with zipfile.ZipFile(dest) as check:
    assert check.testzip() is None and len(set(check.namelist())) == 148
print(hashlib.sha256(dest.read_bytes()).hexdigest(), dest.name)
