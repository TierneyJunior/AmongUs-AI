"""Build the Classic assignment inventory from a local, exact EHR source archive.

This describes selection paths, not a particular lobby's settings or live support.
Never extract, import or execute code from the archive.
"""
import argparse
import csv
import hashlib
import io
import json
from pathlib import Path
import re
import zipfile
from collections import Counter

ROOT = Path(__file__).resolve().parents[1]
REV = 'ce23f0d050f617a59507e5bb0fbfff751d4b5134'
ARCHIVE_SHA = '7f12dcf68d601aefc14a004a25997a972cdd02987db6169da73c3b63f3fd03d2'
SELECTOR = 'Modules/CustomRoleSelector.cs'
HELPER = 'Modules/CustomRolesHelper.cs'
OUTPUT = ROOT / 'CLASSIC_ASSIGNMENT.csv'
# Separate from roles selected by a configured spawn chance.
SPECIAL = {
    'CovenLeader': (178, 'Coven slots and leader option'),
    'LovingCrewmate': (162, 'Lovers enabled and selected'),
    'LovingImpostor': (162, 'Lovers selected with an Impostor partner'),
    'Sunnyboy': (389, 'Jester substitution'),
    'Bard': (390, 'Arrogance substitution'),
    'Nuker': (391, 'Bomber substitution'),
}
CHANGES = {
    'Pestilence': 'PlayerControlPatch', 'Renegade': 'Romantic',
    'VengefulRomantic': 'Romantic', 'RuthlessRomantic': 'Romantic',
    'Deathknight': 'Necromancer', 'Sidekick': 'Jackal', 'Death': 'Reaper',
}
EXTRAS = {
    'addon': 'Evaluate as a modifier, including special assignment rules',
    'status': 'Check allegiance and permissions after transition',
    'ghost': 'Evaluate after death',
    'mode': 'Alternate mode or special identity outside the ordinary pool',
    'sentinel': 'No actor role',
}


def require(condition, reason):
    if not condition:
        raise ValueError(reason)


def sources(archive):
    with archive.open('rb') as stream:
        require(hashlib.file_digest(stream, 'sha256').hexdigest() == ARCHIVE_SHA,
                'Expected the exact pinned GitHub codeload ZIP')
        stream.seek(0)
        with zipfile.ZipFile(stream) as z:
            require(z.comment == REV.encode(), 'Wrong EHR commit')
            prefix = z.namelist()[0]
            return {f[len(prefix):]: z.read(f).decode('utf-8-sig') for f in z.namelist()
                    if f.startswith(prefix) and f.endswith('.cs')}


def registrations(src):
    """Index direct option registrations and RoleBase.StartSetup on this pin."""
    result = {}
    for path, body in src.items():
        if not path.startswith('Roles/Standard/'):
            continue
        def register(name, offset):
            require(name not in result, f'Duplicate registration for {name}')
            result[name] = path + '#' + str(body.count('\n', 0, offset) + 1)
        for cls in re.finditer(r'\bclass (\w+) *: *[^\n{]*(?:RoleBase|CovenBase)\b', body):
            segment = body[cls.start():].split('\n}', 1)[0]
            call = re.search(r'\bStartSetup\(', segment)
            if call:
                register(cls[1], cls.start() + call.start())
        for call in re.finditer(r'\bSetup(?:Single)?RoleOptions\(([^;]+?)\);', body):
            role = call[1].split(',')[2].strip()
            if role in ('role', 'Role'):
                decl = re.findall(r'\b' + role + r'\s*=\s*CustomRoles\.(\w+)', body[:call.start()])
                require(decl, 'Missing constant in ' + path)
                register(decl[-1], call.start())
            else:
                require(role.startswith('CustomRoles.'), 'Check role declaration in ' + path)
                register(role.split('.')[1], call.start())
    return result


def catalog(src):
    rows = {}
    for path in sorted((ROOT / 'bot/data/role_contracts').glob('*.json')):
        data = json.loads(path.read_text(encoding='utf-8'))
        require(data['sourcePin'] == REV[:7], 'Catalog pin changed')
        for row in data['roles']:
            name = row['roleId']
            require(name not in rows, 'Repeated role ' + name)
            rows[name] = row
    number = 0
    values = {}
    for line in src['CustomRoles.cs'].splitlines():
        m = re.fullmatch(r'\s*(\w+)(?:\s*=\s*(\d+))?,?\s*', line.split('//')[0])
        if m:
            number = int(m[2]) if m[2] else number
            values[m[1]] = number
            number += 1
    with (ROOT / 'ROLE_IMPLEMENTATION_STATUS.csv').open(encoding='utf-8-sig', newline='') as stream:
        ledger = {r['name']: int(r['enum_value']) for r in csv.DictReader(stream)}
    require(values == ledger and len(rows) == 585 and rows.keys() == values.keys(),
            'Role ID mismatch between catalog, ledger and upstream enum')
    return rows, values


def build(src):
    rows, values = catalog(src)
    reg = registrations(src)
    roles = lambda text: set(re.findall(r'CustomRoles\.(\w+)', text))
    vanilla = roles(src[HELPER].split('public bool IsVanilla()', 1)[1].split('}', 1)[0])
    pet = roles(src[HELPER].split('OnlySpawnsWithPetsRoleList =', 1)[1].split('];', 1)[0])
    selector = src[SELECTOR].splitlines()
    exclude = roles('\n'.join(selector[123:133]))
    guards = {name: i for i, line in enumerate(selector, 1) if 112 <= i <= 123
              for name in roles(line.split(' when ')[0])}
    change_refs = {}
    for name, stem in CHANGES.items():
        change_refs[name] = next(f'{path}#{i}' for path, text in src.items() if Path(path).stem == stem
                                  for i, line in enumerate(text.splitlines(), 1)
                                  if 'SetCustomRole' in line and name in roles(line))
    buf = io.StringIO(newline='')
    out = csv.writer(buf, lineterminator='\n')
    out.writerow(('enum_value', 'role', 'kind', 'faction', 'selection', 'evidence', 'condition',
                  'pet_basis_check', 'families', 'catalog_policy', 'declared_gaps'))
    counts = Counter()
    for name, value in values.items():
        role = rows[name]
        kind = role['kind']
        if kind != 'main':
            category, why, ref = kind, EXTRAS[kind], 'CustomRoles.cs'
        elif name in vanilla:
            category, why, ref = 'base', 'IsVanilla excluded from random pool', HELPER + '#1681'
        elif name in SPECIAL:
            line, why = SPECIAL[name]
            category, ref = 'conditional', f'{SELECTOR}#{line}'
        elif name in CHANGES:
            category, why, ref = 'transition', 'Reachable after assignment', change_refs[name]
        elif name == 'CovenMember':
            path = 'Roles/Standard/Crewmate/Support/Bane.cs'
            require(name in exclude and 'CustomRoles.CovenMember' in src[path].splitlines()[26]
                    and 'RpcSetCustomRole(erasedRole)' in src[path].splitlines()[27], 'Review Coven erasure')
            category, why, ref = 'transition', 'Coven erasure by Bane or Eraser, also Thief', path + '#27'
        elif name == 'GuardianAngelEHR':
            require(name not in reg and 'GuardianAngelEHR => CustomRoles.GuardianAngel' in src[HELPER],
                    'Review Guardian Angel mapping')
            category, why, ref = 'alias', 'Guardian Angel basis alias, no spawn option or assignment on this pin', HELPER + '#318'
        else:
            require(name in reg and name not in exclude, 'Review selection for ' + name)
            category, ref = 'configured', reg[name]
            why = 'Check enabled chance, count, faction slots and exclusions'
            if name in guards:
                why += f' (selector line {guards[name]})'
            if name == 'Loner':
                why += ' (two Impostors required, selector line 149)'
            if name in ('ImpostorEHR', 'CrewmateEHR'):
                why += ' (also fallback, selector lines 191-200)'
        counts[category] += 1
        families = sorted({action['family'] for action in role['actions']})
        out.writerow((value, name, kind, role['faction'], category, ref, why,
                      int(name in pet), '|'.join(families), role['policyStatus'], len(role['capabilityGaps'])))
    return buf.getvalue().encode(), counts


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('archive', type=Path)
    parser.add_argument('--write', action='store_true', help='Regenerate the checked-in inventory')
    args = parser.parse_args()
    result, counts = build(sources(args.archive))
    if args.write:
        OUTPUT.write_bytes(result)
    require(OUTPUT.read_bytes() == result, 'Inventory stale, review and regenerate with --write')
    print('Classic selection paths only:', dict(counts))


if __name__ == '__main__':
    main()
