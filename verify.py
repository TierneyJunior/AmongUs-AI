"""Offline integrity check for the reviewed beta.4 snapshot. No game or network access."""
from pathlib import Path
from hashlib import sha256
import argparse
import json
import re
import stat
import zipfile

ROOT = Path(__file__).resolve().parent
SOURCE = ROOT / 'source'
REVISION = 'c7f4245c670f7e3fde3a55532b289f76643307dd'


def require(ok, reason):
    if not ok:
        raise SystemExit('Check failed: ' + reason)


def digest(path):
    with path.open('rb') as stream:
        return sha256(stream.read()).hexdigest()


def verify(folder):
    files = {}
    for path in SOURCE.rglob('*'):
        info = path.lstat()
        require(not path.is_symlink() and not getattr(info, 'st_file_attributes', 0)
                & stat.FILE_ATTRIBUTE_REPARSE_POINT, 'linked entry')
        if stat.S_ISDIR(info.st_mode):
            continue
        require(stat.S_ISREG(info.st_mode) and info.st_size < 8 << 20, 'unexpected entry')
        files[path.relative_to(SOURCE).as_posix()] = digest(path)
    require(files.pop('SOURCE.json', '') == '338ddc3c86cfb8896c5d7a037daa1221af6d6f2ad5911da021483ade26bb0c57', 'manifest')
    manifest = json.loads((SOURCE / 'SOURCE.json').read_bytes())
    require(manifest['revision'] == REVISION and manifest['version'] == '0.4.0-beta.4'
            and manifest['publicReleaseAdmitted'] is False, 'revision')
    require(len(files) == 317 and files == manifest['files'], 'source inventory')
    for name in ('LICENSE', 'NOTICE'):
        require(digest(ROOT / name) == files[name], name)
    for doc in (ROOT / 'README.md', ROOT / 'RELEASE.md', ROOT / 'SUPPORT.md'):
        text = doc.read_text(encoding='utf8')
        for link in re.findall(r'\]\(([^)]+)\)', text):
            if not link.startswith('https://'):
                target = (ROOT / link).resolve()
                require(target.is_relative_to(ROOT) and target.exists(), link)
    require(not (ROOT / '.github/workflows').exists(), 'unexpected root workflows')
    print('Verified 318 source files, notices and local links.')
    if folder:
        pins = (ROOT / 'SHA256SUMS.txt').read_text(encoding='ascii').splitlines()
        require(len(pins) == 2, 'archive list')
        for line, kind in zip(pins, ('private', 'source')):
            pin, name = line.split()
            require(name == 'EHR-AI-0.4.0-beta.4-' + kind + '.zip', 'archive name')
            archive = folder / name
            require(archive.stat().st_size < 24 << 20 and digest(archive) == pin, name)
            if kind == 'source':
                with zipfile.ZipFile(archive) as z:
                    require(len(z.namelist()) == 318 and all(
                        z.read(n) == (SOURCE / n).read_bytes() for n in [*files, 'SOURCE.json']
                    ), 'archive contents')
            print('Verified', name)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--archives', type=Path, help='Folder with the two original beta.4 ZIPs')
    verify(parser.parse_args().archives)
