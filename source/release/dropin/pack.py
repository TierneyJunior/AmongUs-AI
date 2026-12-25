"""Deterministic publisher build. Stage a validated core first, then bind its exact bytes to the plugin."""
from pathlib import Path, PurePosixPath
import hashlib
import json
import os
import shutil
import stat
import sys
import zipfile

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
sys.path[:0] = [str(ROOT / 'release/beta'), str(ROOT / 'successor/private_alpha')]
import stage
from stage import require, encode, sha

PLUGIN = 'BepInEx/plugins/EHRAI.PrivateHost.dll'
NAME = stage.PREFIX + '-Windows-x64.zip'
MODEL = 'Qwen3-4B-Instruct-2507-Q3_K_S.gguf'
ASSETS = json.loads((HERE / 'dependencies.json').read_bytes())


def digest(path):
    with path.open('rb') as handle:
        return hashlib.file_digest(handle, 'sha256').hexdigest()


def files(root):
    table = {}
    for f in root.rglob('*'):
        d = f.lstat()
        require(not d.st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT, 'Linked package entry')
        if stat.S_ISDIR(d.st_mode):
            continue
        require(stat.S_ISREG(d.st_mode) and d.st_nlink == 1, 'Expected regular file')
        name = f.relative_to(root).as_posix()
        table[name] = digest(f)
    return dict(sorted(table.items()))


def install_assets(deps, engine):
    # Exact upstream archives only. Extract no remote tools or other hosts from llama.cpp.
    for name, asset in ASSETS.items():
        src = deps / name
        require(src.stat().st_size == asset['bytes'] and digest(src) == asset['sha256'], 'Check ' + name)
        if not name.endswith('.zip'):
            shutil.copyfile(src, engine / name)
            continue
        group = {'dotnet':'Net', 'python':'Python', 'llama':'Voice'}[name.split('-')[0]]
        with zipfile.ZipFile(src) as z:
            for n in z.namelist():
                path = PurePosixPath(n)
                require(path.as_posix() == n and not path.is_absolute() and '..' not in path.parts
                        and not any(x in n for x in ('\\',':','\n','\r')), 'Unsafe package path')
                if group == 'Voice' and not (n.startswith('ggml-cpu-') and n.endswith('.dll') or n in {
                        'llama.dll','llama-common.dll','llama-server-impl.dll','llama-server.exe',
                        'mtmd.dll','ggml.dll','ggml-base.dll','libomp.dll','LICENSE-LLVM-OpenMP'}):
                    continue
                dest = engine / group / n
                dest.parent.mkdir(exist_ok=True, parents=True)
                with dest.open('xb') as output:
                    output.write(z.read(n))
    for required in ('Python/python.exe','Python/python314._pth','Python/LICENSE.txt','Voice/llama-server.exe',
                     'Voice/LICENSE-LLVM-OpenMP','Net/dotnet.exe','Net/LICENSE.txt','Net/ThirdPartyNotices.txt',
                     'LLAMA-LICENSE','QWEN-LICENSE',MODEL):
        require((engine / required).is_file(), 'Missing ' + required)
    (engine / 'origins.json').write_bytes(encode(ASSETS))


def prepare(work, game, deps):
    source = stage.read_files(ROOT)
    stage.verify_source(source)
    import pack_private
    data = pack_private.kit(work/'core', game)
    stage.check_play(data, source)
    base = work/'Install/EHR-AI'
    base.mkdir(parents=True)
    # The isolated legacy launcher is an intermediate audit target only.
    # Its helper, scripts and instructions must not ship in the active package.
    manifest = json.loads(data.pop('build/candidate.json'))
    marker = json.loads(data.pop('kit.json'))
    for name in ('START.cmd','PLAY.cmd','PANEL.cmd','README.md','START HERE.html','CORE_11.md',
                 'build/helper/EHRAI.PrivateHost.dll'):
        data.pop(name)
    manifest['inputs'] = [e for e in manifest['inputs'] if Path(e['name']).parts[0] != 'private_alpha'
                          or Path(e['name']).name in data]
    # Avoid an impossible self-hash. The external receipt binds the final plugin,
    # which embeds the hashes of the entire runnable payload (including this manifest).
    manifest.pop('helper')
    manifest['edition'] = marker['edition'] = 'cockpit'
    data['build/candidate.json'] = encode(manifest)
    marker['files'] = stage.inventory(data)
    data['kit.json'] = encode(marker)
    for n, body in data.items():
        path = base/'Runtime'/n
        path.parent.mkdir(exist_ok=True, parents=True)
        path.write_bytes(body)
    for n in ('attach.py','Read me.txt'):
        (base/n).write_bytes(source['release/dropin/'+n])
    engine = base/'Engine'
    engine.mkdir()
    install_assets(deps, engine)
    pins = files(base)
    payload = ''.join(f'{pin}  {name}\n' for name,pin in pins.items()).encode('ascii')
    (work/'Payload.sha256').write_bytes(payload)
    print('Validated controller, assets and notices:',len(pins),'files',flush=True)


def receipt(base):
    return dict(release=stage.RELEASE, plugin=digest(base.parent/PLUGIN),
                payload=digest(base/'Payload.sha256'), profile='PC 7784 / EHR 8.1.2')


def verify_install(root):
    base = root/'EHR-AI'
    raw = (base/'Payload.sha256').read_bytes()
    expected = {line[66:]:line[:64] for line in raw.decode('ascii').splitlines()}
    require(len(expected) == len(raw.splitlines()) and 200 < len(expected) <= 500, 'Invalid inventory')
    table = files(root)
    require(len({f.lower() for f in table}) == len(table), 'Case collision')
    require(table == {**{'EHR-AI/'+n:pin for n,pin in expected.items()},
                      PLUGIN:digest(root/PLUGIN), 'EHR-AI/install.json':sha(encode(receipt(base))),
                      'EHR-AI/Payload.sha256':sha(raw)}, 'Installed payload drift')
    require(not any(n.endswith(('EHR.dll','Among Us.exe','.pdb','.cmd','.bat','.ps1')) for n in table),
            'Forbidden runtime member')
    require([n for n in table if n.endswith('EHRAI.PrivateHost.dll')] == [PLUGIN], 'Wrong helper count')
    return table


def seal(work):
    stage.verify_source(stage.read_files(ROOT))
    root = work/'Install'
    base = root/'EHR-AI'
    binary = work/'plugin'/Path(PLUGIN).name
    blobs = json.loads((binary.parent/'build.json').read_text(encoding='utf-8-sig'))
    for p in (binary,work/'Payload.sha256',HERE/'attach.py',HERE/'CrewNotice.png'):
        require([row['sha256'].lower() for row in blobs if row['file']==p.name] == [digest(p)], 'Stale plugin')
    body = binary.read_bytes()
    stage.screen(PLUGIN,body,dll=True)
    for p in (work/'Payload.sha256',HERE/'attach.py',HERE/'CrewNotice.png'):
        require(p.read_bytes() in body, 'Embedded input missing')
    (root/PLUGIN).parent.mkdir(parents=True)
    shutil.copyfile(binary,root/PLUGIN)
    shutil.copyfile(work/'Payload.sha256',base/'Payload.sha256')
    (base/'install.json').write_bytes(encode(receipt(base)))
    table = verify_install(root)
    archive = work/NAME
    with zipfile.ZipFile(archive,'x',compression=zipfile.ZIP_DEFLATED,compresslevel=9) as z:
        for n in table:
            entry = zipfile.ZipInfo(n,(2026,1,1,0,0,0))
            entry.create_system, entry.external_attr = 0,32
            entry.compress_type = zipfile.ZIP_STORED if n.endswith('.gguf') else zipfile.ZIP_DEFLATED
            with (root/n).open('rb') as src, z.open(entry,'w') as sink:
                shutil.copyfileobj(src,sink,1<<20)
    with zipfile.ZipFile(archive) as z:
        require(z.namelist()==list(table),'ZIP layout')
        for n,h in table.items():
            with z.open(n) as f:
                require(hashlib.file_digest(f,'sha256').hexdigest()==h,'ZIP mismatch '+n)
    evidence = dict(receipt(base), revision=json.loads((ROOT/'SOURCE.json').read_bytes())['revision'],
                    files=len(table), archive=digest(archive), publicReleaseAdmitted=False)
    (work/'package.json').write_bytes(encode(evidence))
    print(json.dumps(evidence),flush=True)


if __name__ == '__main__':
    mode, work, game, deps = sys.argv[1:]
    work, game, deps = (Path(p).resolve(strict=True) for p in (work,game,deps))
    require(not any(work.is_relative_to(x) for x in (game,deps,ROOT)), 'Use a dedicated build directory')
    if mode == 'stage':
        prepare(work, game, deps)
    elif mode == 'seal':
        seal(work)
    else:
        raise ValueError('stage or seal only')
