"""Build the owner's Local ZIP from a verified candidate. Never place game files in it."""
import argparse
import csv
import hashlib
import io
import json
from pathlib import Path
import sys
import zipfile

HERE = Path(__file__).absolute().parent
SOURCE = HERE.parent
BOT = SOURCE / 'bot'
sys.path.insert(0, str(HERE))
from safe_copy import (BOOT, FOREIGN, HELPER, NAME, OPTIONAL, TARGET, SPEC, child, digest, plain, read, require, save)

REFERENCE = {
    NAME: '209d0cda85a2f86a46b6f3f97843dfee86d18259c987708376f6e1bf87d208e3',
    'Among Us_Data/globalgamemanagers': 'f708946ebd96b4991022b51fc84a57974bc881a6e52f10b7a097fff89589f569',
    'Among Us_Data/il2cpp_data/Metadata/global-metadata.dat': 'f38b682197f55875a4f6360d1083f79944d80890bbe8fbc8304cc94b62db6b06',
    'BepInEx/patchers/Il2CppInteropGcFix.dll': 'aa52e57acc30336b362f0d0f73d43ebb6f2b8de60a0751ef57b8cd1a94875593',
    'GameAssembly.dll': '31042596e987d00a8a2f1e14a74eff3f78adc7852a0ab222d733340b833aa7f1',
    'BepInEx/interop/Assembly-CSharp.dll': '8f3e38f4a88c2aa81fe44ea6db6a5bd7583abae5265c5f95ec8d632f7917711d',
    'BepInEx/plugins/EHR.dll': 'e149c6a2973f440f1cabd12f15c5f2d32fc041ea1d21461fbb899d24fb273561',
}
CHECKS = {'inventory', 'players', 'maps', 'speech', 'destinations', 'routes', 'runtime', 'synthetic-room', 'source', 'personal-view'}
RUNTIME = Path('bin/HeadlessRuntimeHost/release')
BINARY_FILES = {name + '.dll' for name in (
    'HeadlessRuntimeHost', 'LightweightPeer', 'LightweightTransport', 'LightweightTransport.Hazel',
    'EHR.Local.Impostor.Hazel.Abstractions', 'EHR.Local.Impostor.Hazel',
    'Microsoft.Extensions.DependencyInjection.Abstractions', 'Microsoft.Extensions.ObjectPool', 'Serilog',
)} | {'HeadlessRuntimeHost.deps.json', 'HeadlessRuntimeHost.runtimeconfig.json'}


def profile(game):
    names = {rel for rel in BOOT | OPTIONAL | {'Language/template.dat'} if (game / rel).is_file()}
    for folder in ('Among Us_Data', 'dotnet', 'BepInEx/core', 'BepInEx/interop', 'BepInEx/unity-libs'):
        for entry in plain(game / folder).rglob('*'):
            if entry.is_file() and entry.suffix.lower() != '.zip':
                names.add(entry.relative_to(game).as_posix())
    items = {}
    for name in sorted(names):
        f = plain(child(game, name), file=True)
        pin = (name in REFERENCE or name in BOOT or name.startswith(('BepInEx/core/', 'dotnet/')) or
               f.suffix.lower() in FOREIGN and not name.startswith('BepInEx/interop/'))
        items[name] = digest(f) if pin else None
    require(REFERENCE.items() <= items.items() and BOOT <= items.keys(), 'Unexpected game reference build')
    return dict(profile=TARGET, required=items)


def verified(candidate):
    manifest = candidate / 'candidate.json'
    data = read(manifest)
    require(data['target'] == TARGET and data['status'] == 'compiled-only' and data['privateMatch'] == 6 and
            data['sdk'] == '8.0.428', 'Wrong candidate.')
    fingerprint = digest(manifest).upper()
    test_run = None
    for file in sorted((candidate / 'checks').glob('*/receipt.json')):
        record = read(file)
        checks = record.get('checks', [])
        if (record.get('status') == 'offline_checks_passed' and record['manifest'] == fingerprint and
                record['baseCommit'] == data['baseCommit'] and record['helper'] == data['helper'] and
                len(checks) == len(CHECKS) and {c['name'] for c in checks} == CHECKS and
                all(c['outcome'] == 'passed' and digest(child(file.parent, c['log'])).upper() == c['sha256']
                    for c in checks)):
            test_run = record
    require(test_run, 'No completed offline check set for these exact files.')
    for group, folder in (('inputs', SOURCE), ('outputs', candidate)):
        entries = data[group]
        require(len({Path(e['name']) for e in entries}) == len(entries), 'Duplicate manifest entries.')
        for e in entries:
            file = child(folder, Path(e['name']).as_posix())
            require(digest(file).upper() == e['sha256'], 'Build differs in ' + e['name'])
    require(digest(candidate / 'helper' / HELPER).upper() == data['helper'], 'Host helper changed.')
    require(digest(candidate / RUNTIME / 'HeadlessRuntimeHost.dll').upper() == test_run['runtime'],
            'Runtime differs from tested candidate.')
    data['parentManifestSha256'] = fingerprint
    data['offlineChecks'] = sorted(CHECKS)
    return data


def encode(value):
    return (json.dumps(value, indent=2, sort_keys=True) + '\n').encode()


def coverage(tactics, effects):
    table = io.StringIO()
    columns = ['role', 'category', 'selection', 'faction', 'objective', 'approach', 'actions',
               'discussion', 'modifier', 'earlier_observation', 'this_package_live_effect']
    sink = csv.DictWriter(table, fieldnames=columns, lineterminator='\n')
    sink.writeheader()
    observations = {
        'BountyHunter': 'Six target effects recorded in candidate 11',
        'SpeedBooster': 'Earlier task completion and speed change in the test copy',
        'Medic': 'Live 10 round 3 consumed one use and changed assignments. No blocked attack verified.',
        'TrackerEHR': 'Live 10 round 3 provided three personal tracking results. One further attempt was unconfirmed.',
    }
    with (SOURCE / 'CLASSIC_ASSIGNMENT.csv').open(encoding='utf-8-sig') as stream:
        for row in csv.DictReader(stream):
            name = row['role']
            role = tactics.get(name)
            if not role and name not in effects:
                continue
            sink.writerow(dict(role=name, category=row['kind'], selection=row['selection'], faction=row['faction'],
                          objective=role['objective'] if role else '', approach=role['approach'] if role else '',
                          actions=role['rules'] if role else '', discussion=role['meeting'] if role else '',
                          modifier=effects.get(name, ''), earlier_observation=observations.get(name, ''),
                          this_package_live_effect='unverified at packaging'))
    require(len(table.getvalue().splitlines()) == 554, 'Missing role records')
    return table.getvalue().encode('utf-8-sig')


def kit(candidate, game):
    data = verified(candidate)
    sys.path.insert(0, str(BOT))
    import private_cinema
    import private_panel
    import private_ingame
    import private_classic
    import ollama_client
    import setup_preflight
    modules = {Path(module.__file__) for module in list(sys.modules.values()) if
               getattr(module, '__file__', None) and Path(module.__file__).is_relative_to(BOT)}
    require(all(p.suffix == '.py' and p.parent == BOT for p in modules), 'Unexpected local Python modules.')
    entries = {}
    inputs = {Path(e['name']): e for e in data['inputs']}
    selected = []
    def take(path, relative=None):
        key = path.relative_to(SOURCE)
        require(key in inputs, 'Rebuild to include ' + str(key))
        value = path.read_bytes()
        require(hashlib.sha256(value).hexdigest().upper() == inputs[key]['sha256'], 'Source changed.')
        selected.append(inputs[key])
        entries[relative or key.as_posix()] = value

    for app in ('start_private.py', 'game_session.py', 'safe_copy.py', 'START.cmd', 'PLAY.cmd', 'PANEL.cmd',
                'README.md', 'START HERE.html', 'CORE_11.md', 'Orbital-icon.png', 'EHR-AI.png'):
        take(HERE / app, app)
    for p in sorted(modules):
        take(p)
    for name in ('private_classic.tsv', 'private_modifiers.tsv', 'roles_encyclopedia.json',
                 'addon_objective_evidence.json'):
        take(BOT / 'data' / name)
    for p in sorted((BOT / 'data/role_contracts').glob('*.json')):
        take(p)
    take(SOURCE / 'CLASSIC_ASSIGNMENT.csv')
    for p in sorted((SOURCE / 'tools/lightweight_transport_hazel/licenses').glob('*.txt')):
        take(p, 'licenses/' + p.name)
    take(SOURCE / 'tools/lightweight_transport_hazel/DEPENDENCY_PROVENANCE.md', 'licenses/DEPENDENCIES.md')
    for name in ('LICENSE', 'NOTICE'):
        entries[name] = (SOURCE.parent / name).read_bytes()
    upstream = SOURCE.parent / 'release/beta/EHR-LICENSE.txt'
    require(digest(upstream) == '230184f60bae2feaf244f10a8bac053c8ff33a183bcc365b4d8b876d2b7f4809',
            'EHR license differs from the pinned upstream source.')
    entries['licenses/EHR-LICENSE.txt'] = upstream.read_bytes()
    def rows(name):
        with (BOT / 'data' / name).open(encoding='utf-8-sig') as f:
            return {r['role']: r for r in csv.DictReader(f, delimiter='\t')}
    entries['ROLE_COVERAGE.csv'] = coverage(rows('private_classic.tsv'), private_classic.MODIFIERS)
    entries['game-profile.json'] = encode(profile(game))
    data['outputs'] = [e for e in data['outputs'] if Path(e['name']).parent == RUNTIME and
                       Path(e['name']).name in BINARY_FILES]
    require({Path(e['name']).name for e in data['outputs']} == BINARY_FILES, 'Missing runtime component.')
    data['inputs'] = selected
    for entry in data['outputs']:
        path = Path(entry['name'])
        payload = (candidate / path).read_bytes()
        require(hashlib.sha256(payload).hexdigest().upper() == entry['sha256'], 'Runtime changed.')
        entries['build/' + path.as_posix()] = payload
    helper = (candidate / 'helper' / HELPER).read_bytes()
    require(hashlib.sha256(helper).hexdigest().upper() == data['helper'], 'Helper changed.')
    entries['build/helper/' + HELPER] = helper
    from beta_dependencies import verify_libraries
    entries['licenses/RESTORED.json'] = encode(verify_libraries(candidate, data, entries, RUNTIME))
    entries['build/candidate.json'] = encode(data)
    files = {key: hashlib.sha256(content).hexdigest() for key, content in entries.items()}
    entries['kit.json'] = encode(dict(release=SPEC, profile=TARGET, privateMatch=6, files=files,
                                      publicReleaseAdmitted=False))
    return entries


def pack(candidate, game, output):
    require(not output.exists() and not any(output.is_relative_to(path) for path in (game, SOURCE.parent, candidate)),
            'Use a new external staging folder.')
    entries = kit(candidate, game)
    require(len(set(k.lower() for k in entries)) == len(entries), 'Duplicate package item.')
    plain(output, create=True)
    name = 'EHR-AI-' + SPEC + '-private.zip'
    target = output / name
    with zipfile.ZipFile(target, 'x', compression=zipfile.ZIP_DEFLATED, compresslevel=9) as archive:
        for key, payload in sorted(entries.items()):
            child(output, key)
            meta = zipfile.ZipInfo(key, (2026, 1, 1, 0, 0, 0))
            meta.create_system = 0
            meta.external_attr = 32
            archive.writestr(meta, payload, compress_type=zipfile.ZIP_DEFLATED, compresslevel=9)
    with zipfile.ZipFile(target, 'r') as archive:
        require(not archive.testzip() and all(archive.read(f) == entries[f] for f in archive.namelist()),
                'Archive failed round-trip.')
    summary = dict(release=SPEC, name=name, sha256=digest(target), bytes=target.stat().st_size, files=len(entries),
                   candidate=digest(candidate / 'candidate.json'), publicReleaseAdmitted=False)
    save(output / 'package.json', summary)
    print(json.dumps(summary))


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    for arg in ('candidate', 'game', 'out'):
        parser.add_argument('--' + arg, type=Path, required=True)
    args = parser.parse_args()
    pack(plain(args.candidate.absolute()), plain(args.game.absolute()), args.out.absolute())
