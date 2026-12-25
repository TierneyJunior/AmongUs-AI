"""Check the source, site links and optional release archives locally. No game, model or network."""
from pathlib import Path
from hashlib import file_digest, sha256
import argparse
import json
import re
import stat
from urllib.parse import unquote, urlsplit
import zipfile

ROOT = Path(__file__).resolve().parent
SOURCE = ROOT / 'source'
VERSION = '1.0.0'
MANIFEST = 'fe0489f87d9d06d1dfc569c1d8a4196372ea6de247950d2242fbb1921fabdd8d'


def require(ok, reason):
    if not ok:
        raise SystemExit('Check failed: ' + reason)


def digest(path):
    with path.open('rb') as stream:
        return file_digest(stream, 'sha256').hexdigest()


def local_links():
    for rel in ('README.md', 'SUPPORT.md', 'RELEASE.md', 'docs/index.html', 'source/README.md'):
        path = ROOT / rel
        text = path.read_text('utf8')
        links = re.findall(r'\]\(([^)]+)\)|(?:src|href|poster)="([^"]+)"', text)
        for parts in links:
            link = next(filter(bool,parts))
            url = urlsplit(link)
            if url.scheme == 'https':
                require(url.netloc and not url.username,link)
                continue
            require(not url.scheme and not url.netloc, link)
            target = (path.parent / unquote(url.path)).resolve() if url.path else path
            require(target.is_relative_to(ROOT) and target.is_file(),link)
            if url.fragment:
                require('id="'+url.fragment+'"' in target.read_text('utf8'),link)
        require((ROOT/'NOTICE').read_text('utf8').strip().splitlines()[-1] in text, 'Notice in '+rel)


def verify(folder):
    files = {}
    for path in SOURCE.rglob('*'):
        info = path.lstat()
        require(not path.is_symlink() and not getattr(info,'st_file_attributes',0)
                & stat.FILE_ATTRIBUTE_REPARSE_POINT, 'linked entry')
        if stat.S_ISDIR(info.st_mode):
            continue
        require(stat.S_ISREG(info.st_mode) and info.st_size < 8 << 20, 'unexpected entry')
        files[path.relative_to(SOURCE).as_posix()] = digest(path)
    require(files.pop('SOURCE.json','') == MANIFEST, 'manifest')
    manifest = json.loads((SOURCE/'SOURCE.json').read_bytes())
    require(manifest['version'] == VERSION and manifest['publicReleaseAdmitted'] is False, 'version')
    require(files == manifest['files'] and len(files)>300, 'source inventory')
    for name in ('LICENSE','NOTICE'):
        require(digest(ROOT/name)==files[name], name)
    require(not (ROOT/'.github/workflows').exists(),'unexpected root workflows')
    local_links()
    print('Verified',len(files)+1,'source files, notices and local links')
    if not folder:
        return
    pins = (ROOT/'SHA256SUMS.txt').read_text('ascii').splitlines()
    require(len(pins)==2,'archive list')
    for line,kind in zip(pins,('Windows-x64','source')):
        pin,name = line.split()
        require(name=='EHR-AI-'+VERSION+'-'+kind+'.zip' and re.fullmatch('[0-9a-f]{64}',pin),'archive name')
        archive = folder/name
        # The Windows ZIP includes a 4B model. Verify its digest before reading any entries.
        limit = (2 << 30) if kind == 'Windows-x64' else (64 << 20)
        require(0 < archive.stat().st_size < limit and digest(archive) == pin, name)
        with zipfile.ZipFile(archive) as z:
            names = z.namelist()
            require(len(names)==len({n.lower() for n in names})<=512,'file names')
            require(all(n and '\\' not in n and ':' not in n and
                        all(part not in ('', '.', '..') for part in n.split('/')) for n in names),
                    'relative ZIP paths')
            if kind=='source':
                require(set(names)==set(files)|{'SOURCE.json'} and all(
                    z.read(n)==(SOURCE/n).read_bytes() for n in names),'source contents')
            else:
                prefix = 'EHR-AI/'
                receipt = json.loads(z.read(prefix+'install.json'))
                ledger = z.read(prefix+'Payload.sha256')
                plugin = 'BepInEx/plugins/EHRAI.PrivateHost.dll'
                require(receipt['release']==VERSION and receipt['plugin']==sha256(z.read(plugin)).hexdigest()
                        and receipt['payload']==sha256(ledger).hexdigest() and ledger in z.read(plugin),'plugin binding')
                hashes = {prefix+line[66:]:line[:64] for line in ledger.decode('ascii').splitlines()}
                require(set(names)==set(hashes)|{plugin,prefix+'Payload.sha256',prefix+'install.json'},'payload')
                for member,pin in hashes.items():
                    with z.open(member) as f:
                        require(file_digest(f,'sha256').hexdigest()==pin,member)
                require(json.loads(z.read(prefix+'Runtime/build/candidate.json'))['baseCommit']==manifest['revision'],
                        'source revision')
        print('Verified',name)


if __name__=='__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--archives',type=Path,help='Folder with Windows and source ZIPs')
    verify(parser.parse_args().archives)
