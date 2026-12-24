"""Create a clean source snapshot and check a matching private candidate. Never publishes."""
import argparse
import csv
from hashlib import sha256
from io import StringIO
import json
from pathlib import Path, PurePosixPath
import re
import stat
import subprocess
import sys
import zipfile

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
RELEASE = '0.4.0-beta.4'
PREFIX = 'EHR-AI-' + RELEASE
SOURCE_NAME = PREFIX + '-source.zip'
PLAY_NAME = PREFIX + '-private.zip'
PC_NAME = PREFIX + '-second-PC.zip'
SOURCE_LIST = HERE / 'source-files.txt'
PC = ('1 Before.cmd', '2 After.cmd', 'README.md', 'check_pc.py')
ADMIN = ('BUILD.md', 'EHR-LICENSE.txt', 'source-files.txt', 'stage.py', 'check_setup.py', 'check_orbit.py', 'check_studio.py', 'check_host_exit.ps1')
PIN = '7f12dcf68d601aefc14a004a25997a972cdd02987db6169da73c3b63f3fd03d2'
EXCLUDE = re.compile(rb'(?i)\b[a-z]:[\\/]+(?:users|projects|games|windows|program files)\b|'
                     rb'-----BEGIN (?:[A-Z ]+ )?PRIVATE KEY-----|(?:gh[pousr]_|github_pat_)[a-zA-Z0-9_]{25,}'
                     rb'|https?://\S{1,70}?:\S{1,65}?@[^/\s]+/|(?:AKIA|ASIA)[A-Z0-9]{16}\b')
CODE = {'.txt', '.ps1', '.cmd', '.md', '.json', '.cs', '.csproj', '.py', '.tsv', '.csv',
        '.patch', '.html', '.targets', '.props', ''}


def require(condition, message):
    if not condition:
        raise ValueError(message)


def sha(data):
    return sha256(data).hexdigest()


def encode(data):
    return (json.dumps(data, indent=2, sort_keys=True) + '\n').encode('utf-8')


def screen(name, body, *, dll=False):
    parts = PurePosixPath(name)
    require(parts.as_posix() == name and parts.parts and not parts.is_absolute()
            and not any(s in ('..', '.', '.git', 'obj', 'node_modules', '__pycache__')
                        or s.endswith((' ', '.')) or any(c in s for c in '\\:\n\r\x00') for s in parts.parts),
            'Invalid path ' + name)
    require(not name.startswith('.github/') and len(name) <= 200 and len(body) < 8 << 20, 'Unexpected member ' + name)
    require(not EXCLUDE.search(body) and (not dll or not EXCLUDE.search(body.replace(b'\0', b''))),
            'Local or sensitive pattern in ' + name)
    # Only the two approved Orbital images can enter the source or play archive.
    artwork = {'EHR-AI.png': '68b47e0b96aa9fb26066ac89c3c8ae5869f91ca0b7a7182b506888e06c1f26bd', 'Orbital-icon.png': '95f2d6e54a4d1a50c38c8d9fcee844111b1725c0938767b05527e47dcf6151a7'}
    if parts.name in artwork:
        require(name in (parts.name, 'successor/private_alpha/' + parts.name)
                and sha(body) == artwork[parts.name], 'Unexpected artwork ' + name)
        return
    if dll:
        require(body.startswith(b'MZ') and name.endswith('.dll'), 'Invalid library ' + name)
    else:
        require((parts.suffix in CODE or name == 'successor/.github/workflows/build.yml')
                and b'\0' not in body and not body.startswith(b'MZ'), 'Unexpected non-source file ' + name)
        body.decode('utf-8-sig')


def source_names():
    paths = SOURCE_LIST.read_text('utf-8').splitlines()
    require(sorted(set(paths)) == paths and all(p.startswith('successor/') for p in paths), 'Source list order')
    allowed = set(paths) | {'LICENSE', 'NOTICE', 'README.md'}
    allowed.update('release/beta/' + f for f in ADMIN)
    allowed.update('release/beta/pc-check/' + f for f in PC)
    return allowed


def read_files(root):
    members = {}
    for file in root.rglob('*'):
        s = file.lstat()
        require(not getattr(s, 'st_file_attributes', 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT
                and not file.is_symlink(), 'Linked entry in source export')
        if not file.is_dir():
            require(stat.S_ISREG(s.st_mode) and s.st_nlink == 1 and s.st_size < 8 << 20, 'Unexpected file')
            members[file.relative_to(root).as_posix()] = file.read_bytes()
    return members


def inventory(members):
    return {n: sha(v) for n, v in sorted(members.items())}


def verify_source(members):
    require(set(members) == source_names() | {'SOURCE.json'}, 'Missing or unexpected source members')
    record = json.loads(members['SOURCE.json'])
    require(record['schema'] == 1 and record['version'] == RELEASE and record['publicReleaseAdmitted'] is False
            and re.fullmatch('[a-f0-9]{40}', record['revision'])
            and record['files'] == inventory({n: v for n, v in members.items() if n != 'SOURCE.json'}),
            'Source file digest or revision mismatch')
    for name, body in members.items():
        screen(name, body)
    require(members['README.md'] == members['release/beta/BUILD.md'], 'Inconsistent rebuild guide')
    return record


def archive(path, members):
    require(not path.exists() and not path.resolve().is_relative_to(ROOT), 'Use a fresh external destination')
    path.parent.mkdir(parents=True, exist_ok=True)
    with zipfile.ZipFile(path, 'x') as z:
        for k, body in sorted(members.items()):
            info = zipfile.ZipInfo(k, (2026, 1, 1, 0, 0, 0))
            info.create_system, info.external_attr = 0, 32
            z.writestr(info, body, compress_type=zipfile.ZIP_DEFLATED, compresslevel=9)
    require(contents(path) == members, 'ZIP round trip failed')


def contents(path):
    require(path.is_file() and path.stat().st_size < 24 << 20, 'Missing or oversized ZIP')
    with zipfile.ZipFile(path) as z:
        names = z.namelist()
        require(len(names) == len({k.lower() for k in names}) <= 500
                and sum(i.file_size for i in z.infolist()) < 48 << 20
                and all(i.file_size < 8 << 20 and not i.flag_bits & 1 and
                        stat.S_IFMT(i.external_attr >> 16) in (0, stat.S_IFREG) for i in z.infolist())
                and not z.testzip(), 'Unsupported archive layout')
        return {k: z.read(k) for k in names}


def export(out):
    def git(*args):
        return subprocess.check_output(['git', '--no-replace-objects', '--no-lazy-fetch', *args],
                                       cwd=ROOT, timeout=50)
    require(not git('status', '--porcelain=v1', '-uall'), 'Use a clean release worktree')
    revision = git('rev-parse', 'HEAD').decode().strip()
    tracked = {}
    for line in git('ls-tree', '-r', '-z', revision).split(b'\0'):
        if not line:
            continue
        meta, name = line.split(b'\t', 1)
        mode, kind, ref = meta.decode().split()
        if kind == 'blob' and mode in ('100644', '100755'):
            tracked[name.decode('utf8')] = ref
    names = {n: n if n != 'README.md' else 'release/beta/BUILD.md' for n in sorted(source_names())}
    ids = [tracked[k] for k in names.values()]
    # Export only committed bytes. Windows command files use native CRLF on extraction.
    batch = subprocess.run(['git', '--no-replace-objects', '--no-lazy-fetch', 'cat-file', '--batch'],
        cwd=ROOT, check=True, input=('\n'.join(ids)+'\n').encode(), stdout=subprocess.PIPE, timeout=90).stdout
    pos = 0
    snapshot = {}
    for name, oid in zip(names, ids):
        end = batch.index(b'\n', pos)
        ref, kind, size = batch[pos:end].decode().split()
        require(ref == oid and kind == 'blob', 'Git member changed')
        body = batch[end+1:end+1+int(size)]
        pos = end + 2 + int(size)
        if name.endswith('.cmd'):
            body = body.replace(b'\r\n', b'\n').replace(b'\n', b'\r\n')
        snapshot[name] = body
    require(pos == len(batch) and revision == git('rev-parse', 'HEAD').decode().strip(), 'Revision moved')
    snapshot['SOURCE.json'] = encode(dict(schema=1, revision=revision, version=RELEASE,
                                           publicReleaseAdmitted=False, files=inventory(snapshot)))
    verify_source(snapshot)
    archive(out / SOURCE_NAME, snapshot)
    print('Source', revision, len(snapshot), sha((out / SOURCE_NAME).read_bytes()))


def check_play(play, source):
    s = verify_source(source)
    kit = json.loads(play['kit.json'])
    manifest = json.loads(play['build/candidate.json'])
    require(kit['release'] == RELEASE and kit['publicReleaseAdmitted'] is False
            and kit['profile'] == manifest['target'] == 'PC 2026.12.1 / EHR 8.1.2'
            and kit['privateMatch'] == manifest['privateMatch'] == 5
            and manifest['baseCommit'] == s['revision'] and manifest['sdk'] == '8.0.428'
            and len(manifest['offlineChecks']) == 9
            and kit['files'] == inventory({n: v for n, v in play.items() if n != 'kit.json'}), 'Kit identity')
    helper = 'build/helper/EHRAI.PrivateHost.dll'
    require(sha(play[helper]).upper() == manifest['helper'], 'Invalid host helper')
    libs = {'HeadlessRuntimeHost', 'LightweightPeer', 'LightweightTransport', 'LightweightTransport.Hazel',
            'EHR.Local.Impostor.Hazel.Abstractions', 'EHR.Local.Impostor.Hazel',
            'Microsoft.Extensions.DependencyInjection.Abstractions', 'Microsoft.Extensions.ObjectPool', 'Serilog'}
    prefix = 'build/bin/HeadlessRuntimeHost/release/'
    expected = {prefix + f + '.dll' for f in libs} | {prefix + 'HeadlessRuntimeHost' + q
                                                       for q in ('.deps.json', '.runtimeconfig.json')}
    outputs = {'build/' + Path(x['name']).as_posix(): x['sha256'].lower() for x in manifest['outputs']}
    require(len(manifest['outputs']) == len(expected) and set(outputs) == expected
            and inventory({k: play[k] for k in expected}) == outputs, 'Runtime inventory')
    legal = json.loads(play['licenses/RESTORED.json'])
    require(len(legal) == 3 and sum(x['additionalNotice'] is not None for x in legal) == 2, 'Notices missing')
    for entry in legal:
        require(outputs[prefix + Path(entry['member']).name] == entry['librarySha256'], 'Library receipt')
        extra = entry['additionalNotice']
        if extra:
            require(extra.startswith('licenses/Microsoft.Extensions.') and extra.endswith('-THIRD-PARTY-NOTICES.txt')
                    and sha(play[extra]) == entry['noticeSha256'], 'Notice digest')
            expected.add(extra)
    for label, relative in (('NOTICE', 'NOTICE'), ('LICENSE', 'LICENSE'),
                            ('licenses/EHR-LICENSE.txt', 'release/beta/EHR-LICENSE.txt')):
        require(play[label] == source[relative], 'Attribution mismatch')
        expected.add(label)
    for i in manifest['inputs']:
        p = Path(i['name'])
        name = p.as_posix()
        if name.startswith('private_alpha/'):
            name = p.name
        elif name.startswith('tools/'):
            name = 'licenses/' + ('DEPENDENCIES.md' if p.name == 'DEPENDENCY_PROVENANCE.md' else p.name)
        require(name not in expected and name in play and play[name] == source['successor/' + p.as_posix()]
                and sha(play[name]).upper() == i['sha256'], 'Unmatched source ' + name)
        expected.add(name)
    expected.update({helper, 'kit.json', 'build/candidate.json', 'ROLE_COVERAGE.csv',
                     'game-profile.json', 'licenses/RESTORED.json'})
    require(set(play) == expected and {'PLAY.cmd', 'START.cmd', 'PANEL.cmd', 'START HERE.html',
            'bot/private_ingame.py', 'bot/private_cinema.py', 'bot/private_studio.py', 'README.md', 'licenses/Microsoft.MIT.txt',
            'licenses/Impostor.Hazel.MIT.txt', 'licenses/Serilog.APACHE-2.0.txt'} <= expected, 'Unexpected kit contents')
    for k, body in play.items():
        screen(k, body, dll=k.endswith('.dll'))
    roles = list(csv.DictReader(StringIO(play['ROLE_COVERAGE.csv'].decode('utf-8-sig'))))
    require(len(roles) == len({r['role'] for r in roles}) == 553
            and all(r['this_package_live_effect'] == 'unverified at packaging' for r in roles),
            'Incomplete or unsupported role evidence')
    disclaimer = play['NOTICE'].rstrip().splitlines()[-1]
    require(disclaimer.startswith(b'This mod is not affiliated') and
            all(disclaimer in value for value in (play['README.md'], play['START HERE.html'], source['README.md'])),
            'Missing public disclaimer')
    return dict(revision=s['revision'], files=len(play), sourceFiles=len(source),
                directInputs=len(manifest['inputs']), runtimeFiles=len(outputs),
                hostHelper=manifest['helper'].lower(), offlineChecks=manifest['offlineChecks'],
                roles=len(roles), publicReleaseAdmitted=False)


def compare(src, kit, other, out):
    source, play = contents(src), contents(kit)
    stats = check_play(play, source)
    require(kit.resolve() != other.resolve() and not kit.samefile(other), 'Supply separate builds')
    second = contents(other)
    changed = sorted(k for k in set(play) | set(second) if play.get(k) != second.get(k))
    require(not changed, 'Rebuild mismatch ' + ', '.join(changed))
    require(kit.read_bytes() == other.read_bytes(), 'Same members but different archive encoding')
    require(not out.exists() and not out.resolve().is_relative_to(ROOT), 'Choose a fresh comparison output')
    out.mkdir(parents=True)
    player_bytes = kit.read_bytes()
    pin = sha(player_bytes)
    pc = {n: source['release/beta/pc-check/' + n].replace(b'__ZIP_PIN__', pin.encode()) for n in PC}
    require(all(pin.encode() in pc[k] for k in ('README.md', 'check_pc.py')), 'PC checker pin')
    pc[PLAY_NAME] = player_bytes
    archive(out / PC_NAME, pc)
    (out / PLAY_NAME).write_bytes(player_bytes)
    (out / SOURCE_NAME).write_bytes(src.read_bytes())
    stats['sha256'] = inventory({n: (out / n).read_bytes() for n in (PLAY_NAME, SOURCE_NAME, PC_NAME)})
    stats['comparison'] = 'two byte-identical locally rebuilt play archives'
    (out / 'review.json').write_bytes(encode(stats))
    with (out / 'SHA256SUMS.txt').open('x', encoding='utf8', newline='\n') as f:
        for name, digest in stats['sha256'].items():
            f.write(f'{digest}  {name}\n')
    print(json.dumps(stats, indent=2))


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(required=True, dest='action')
    commands.add_parser('verify-source')
    commands.add_parser('export').add_argument('out', type=Path)
    compare_args = commands.add_parser('compare')
    for arg in ('source', 'first', 'second', 'out'):
        compare_args.add_argument(arg, type=Path)
    args = parser.parse_args()
    if args.action == 'verify-source':
        record = verify_source(read_files(ROOT))
        print('Verified source', record['revision'], len(record['files']))
    elif args.action == 'export':
        export(args.out)
    else:
        compare(args.source, args.first, args.second, args.out)
