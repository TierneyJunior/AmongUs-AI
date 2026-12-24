"""Read-only, local owner test for a pinned private ZIP. No uploads or game changes."""
from __future__ import annotations

from collections import Counter
from pathlib import Path
from datetime import datetime, timezone
import csv
import ctypes
import hashlib
import json
import os
import re
import stat
import subprocess
import sys
import time
import winreg
import zipfile

HERE = Path(__file__).absolute().parent
ROOT = Path(os.environ['LOCALAPPDATA']) / 'EHR-AI'
LIVE = ROOT / 'Beta-20261201'
PROFILE = Path(os.environ['USERPROFILE']) / 'AppData/LocalLow/Innersloth/Among Us'
REG = r'Software\Innersloth\Among Us'
PIN = '__ZIP_PIN__'
NAME = 'EHR-AI-0.4.0-beta.4-private.zip'
FILE = HERE / NAME
BASE = HERE / 'before.local.json'
REPORT = HERE / 'report.json'
LIMIT = 180
started = time.monotonic()


class Incomplete(Exception):
    pass


def require(ok, reason):
    if not ok:
        raise Incomplete(reason)


def disk(path):
    require(path.is_absolute() and re.fullmatch('[a-zA-Z]:', path.drive)
            and ctypes.windll.kernel32.GetDriveTypeW(str(path.anchor)) == 3,
            'Choose a local fixed drive.')
    for point in (*reversed(path.parents), path):
        require(point.name not in ('.', '..') and
                not (point.lstat().st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT),
                'Move the check outside cloud sync and linked folders.')
    return path


def raw(path, size=4 << 20):
    require(time.monotonic() - started < LIMIT, 'The three-minute check limit expired.')
    require(disk(path).is_file() and path.stat().st_size <= size, 'Outside the expected file size.')
    return path.read_bytes()


def read(path):
    return json.loads(raw(path).decode('utf-8-sig'))


def digest(data):
    return hashlib.sha256(data).hexdigest()


def source_hash(path):
    before = disk(path).stat()
    require(path.is_file() and before.st_size < (3 << 30), 'Unexpected game or save file.')
    h = hashlib.sha256()
    with path.open('rb') as f:
        for chunk in iter(lambda: f.read(1 << 20), b''):
            require(time.monotonic() - started < LIMIT, 'The three-minute check limit expired.')
            h.update(chunk)
    after = path.stat()
    require((before.st_size, before.st_mtime_ns, before.st_ino) ==
            (after.st_size, after.st_mtime_ns, after.st_ino), 'A file changed during inspection.')
    return h.hexdigest()

def fingerprint(value):
    return digest(json.dumps(value, separators=(',', ':'), sort_keys=True,
                             default=lambda b: b.hex() if isinstance(b, bytes) else str(b)).encode())


def settings():
    # No key name, value, file name or machine identifier leaves this comparison.
    def branch(key):
        descendants, items, _ = winreg.QueryInfoKey(key)
        require(descendants <= 100 and items <= 5000, 'Unexpected preference tree.')
        result = {'values': sorted(winreg.EnumValue(key, k) for k in range(items)), 'keys': {}}
        for k in range(descendants):
            name = winreg.EnumKey(key, k)
            with winreg.OpenKey(key, name) as child:
                result['keys'][name] = branch(child)
        return result
    try:
        with winreg.OpenKey(winreg.HKEY_CURRENT_USER, REG) as key:
            preferences = branch(key)
    except FileNotFoundError:
        preferences = None
    files = {}
    if PROFILE.exists():
        disk(PROFILE)
        def fail(err):
            raise err
        for base, folders, names in os.walk(PROFILE, onerror=fail):
            for name in folders:
                disk(Path(base) / name)
            for name in names:
                path = Path(base) / name
                rel = path.relative_to(PROFILE).as_posix()
                if rel.lower() not in ('player.log', 'player-prev.log'):
                    require(len(files) < 12000, 'Unexpected number of save files.')
                    files[rel] = source_hash(path)
    return fingerprint(files), fingerprint(preferences)


def idle():
    root = Path(os.environ['SystemRoot']) / 'System32'
    output = subprocess.check_output([str(root / 'tasklist.exe'), '/FO', 'CSV', '/NH'],
             stderr=subprocess.DEVNULL, timeout=10, creationflags=subprocess.CREATE_NO_WINDOW)
    names = {row[0].strip().lower() for row in csv.reader(output.decode('mbcs', errors='replace').splitlines()) if row}
    require('tasklist.exe' in names and names.isdisjoint({'among us.exe', 'steam.exe', 'headlessruntimehost.exe'}),
            'Close the game, Steam and the private session before checking.')


def record(path, data):
    disk(HERE)
    with path.open('x', encoding='utf-8') as f:
        json.dump(data, f, indent=2, sort_keys=True)
        f.write('\n')


def pinned():
    require(digest(raw(FILE, 8 << 20)) == PIN, 'Use the original private ZIP next to this check.')
    with zipfile.ZipFile(FILE) as z:
        manifest = z.read('build/candidate.json')
        kit = z.read('kit.json')
        require(json.loads(kit)['publicReleaseAdmitted'] is False, 'Expected the private kit.')
        build = {
            'helper': digest(z.read('build/helper/EHRAI.PrivateHost.dll')).upper(),
            'manifest': digest(manifest).upper(),
            'revision': json.loads(manifest)['baseCommit'],
            'runtime': digest(z.read('build/bin/HeadlessRuntimeHost/release/HeadlessRuntimeHost.dll')).upper(),
        }
        return digest(kit), build, json.loads(z.read('game-profile.json'))['required']


def source(folder, required):
    require(disk(folder).is_dir() and ROOT not in folder.parents and
            folder not in HERE.parents and folder != HERE, 'Keep the checker outside both game folders.')
    hashes = {}
    optional = {'BepInEx/plugins/Mini.RegionInstall.dll', '.doorstop_version', 'OriginalRoleColors.json'}
    for name, pin in required.items():
        file = folder / name
        if name in optional and not file.exists():
            continue
        hashes[name] = source_hash(file)
        require(not pin or hashes[name] == pin.lower(), 'A required source file has a different version.')
    return fingerprint(hashes), len(hashes)


def checkpoint(p, kit, build, earliest):
    c = p / 'controller'
    plan, terminal, cleanup = read(p / 'plan.json'), read(p / 'terminal.json'), read(c / 'cleanup.json')
    def utc(text):
        dt = datetime.fromisoformat(text)
        require(dt.utcoffset() is not None, 'Timestamps are incomplete.')
        return dt
    require(earliest <= utc(plan['utc']) <= utc(terminal['utc']) <= datetime.now(timezone.utc),
            'Session is outside the test interval.')
    require(p.name == plan['run_id'] == terminal['run_id'] and plan['privateLocal'] is True
            and all(plan['preflight'][k] == 0 for k in ('games', 'steam', 'runtime'))
            and plan['map'] == 'The Skeld' and plan['mode'] == 'Classic'
            and plan['trial'] is False and plan['publicReleaseAdmitted'] is False
            and cleanup['public_release'] is False and plan['kit'] == kit
            and all(plan['build'][k] == cleanup[k] == value for k, value in build.items()),
            'This session has a different kit, version or game mode.')
    require(terminal['stage'] == 'stopped' and terminal['exit'] == terminal['controllerResult']
            == cleanup['returncode'] == cleanup['dropped'] == 0 and not terminal['forced']
            and terminal['helperArchived'] and not cleanup['failure'] and not cleanup['forced']
            and cleanup['exited'] and cleanup['streams'] and cleanup['source_drain']
            and cleanup['model_stopped'] and cleanup['stop_reason'] == 'manual-stop',
            'The session did not finish with a clean manual stop.')
    require(source_hash(p / 'retired-helper.bin').upper() == build['helper'],
            'Missing or different retired helper.')
    saved = read(p / 'before/files.json')
    require(isinstance(saved, dict) and 0 < len(saved) <= 16000, 'Missing backup inventory.')
    for path, pin in saved.items():
        parts = path.split('/')
        require((path == 'profile.reg' or parts[0] in {'profile', 'ehr', 'settings'})
                and all(part and part not in {'.', '..'} and ':' not in part and chr(92) not in part
                        and not part.endswith((' ', '.')) for part in parts), 'Unexpected backup path.')
        require(source_hash(p.joinpath('before', *parts)) == pin, 'A backup changed after launch.')
    events = [json.loads(line) for line in raw(c / 'events.jsonl', 16 << 20).splitlines()]
    require(events and all(i['event'] != 'state' or (not i.get('fault') and i['status'] != 'failed')
                           for i in events), 'Review guest errors locally.')
    rounds = {i['round'] for i in events if i['event'] == 'state' and i['status'] in ('playing', 'ghost')}
    require(rounds and rounds == set(range(1, len(rounds)+1)) and len(rounds) <= 50
            and len(list(c.glob('round-*.json'))) == len(rounds), 'Missing or incomplete round.')
    counts = []
    for n in sorted(rounds):
        card = read(c / ('round-%d.json' % n))
        current = [i for i in events if i.get('round') == n]
        actions = [i for i in current if i['event'] == 'action']
        active = {i['slot'] for i in current if i['event'] == 'state' and i.get('owned')
                  and i['status'] in ('playing', 'ghost')}
        ready = {i['slot'] for i in actions if i['kind'] == 'ready' and i['outcome'] == 'sent'}
        ended = [i for i in actions if i['kind'] == 'end' and i['outcome'] == 'confirmed']
        done = {i['slot']: i['detail'] for i in ended}
        require(card['round'] == n and 1 <= len(active) == len(ended) <= 14
                and active == set(done) == ready and done == card['results']
                and all(card['counters'][slot]['end.confirmed'] == 1 for slot in done),
                'The full set of joined, playing and finished guests did not match.')
        totals = Counter(i['kind'] for i in actions if i['outcome'] == 'confirmed')
        counts.append(dict(guests=len(active), votes=totals['vote'], tasks=totals['task']))
    return counts


def folder_pick(prompt, initial=None):
    import tkinter as tk
    from tkinter import filedialog
    window = tk.Tk()
    window.withdraw()
    try:
        chosen = filedialog.askdirectory(parent=window, title=prompt,
                                         initialdir=initial, mustexist=True)
    finally:
        window.destroy()
    require(chosen, 'Cancelled. No report was written.')
    return disk(Path(chosen))


def check_archive(folder, kit, build, earliest):
    require(disk(folder).parent == ROOT and folder != LIVE and not os.path.lexists(LIVE)
            and not os.path.lexists(folder / 'active-helper.json')
            and not os.path.lexists(folder / 'Game/BepInEx/plugins/EHRAI.PrivateHost.dll'),
            'Close, recover if needed, then rename only the private copy as documented.')
    require(read(folder / 'copy.json')['folder'] == 'Game', 'Choose the renamed private copy folder.')
    sessions = list(disk(folder / 'Sessions').iterdir())
    require(len(sessions) == 1 and disk(sessions[0]).is_dir(),
            'The owner test covers exactly one launch, from a clean folder.')
    return checkpoint(sessions[0], kit, build, earliest)


def main(stage):
    require(sys.version_info[:2] == (3, 13) and sys.maxsize > 2**32,
            'Use the 64-bit Windows Python 3.13 launcher.')
    disk(HERE)
    require(HERE != ROOT and ROOT not in HERE.parents and not os.path.lexists(LIVE),
            'The test requires no active Beta-20261201 folder. Read README first.')
    require(stage in ('before', 'after') and not os.path.lexists(REPORT),
            'Use the Before or After button in a fresh folder. Keep previous reports.')
    idle()
    kit, build, required = pinned()
    if stage == 'before':
        require(not os.path.lexists(BASE), 'A baseline already exists here. Keep it for After.')
    else:
        base = read(BASE)
        require(base['kit'] == kit, 'Choose the same kit as Before.')
        earliest = datetime.fromisoformat(base['checked'])
        counts = check_archive(folder_pick('Select the renamed Beta-20261201 backup under EHR-AI', ROOT),
                               kit, build, earliest)
    folder = folder_pick('Select the original EHR game folder containing Among Us.exe')
    print('Reading game files and comparing the local save profile...')
    key = fingerprint(os.path.normcase(str(folder)))
    identity, count = source(folder, required)
    files, prefs = settings()
    idle()
    require(not os.path.lexists(LIVE), 'Private copy became active during the check.')
    if stage == 'before':
        record(BASE, dict(kit=kit, checked=datetime.now(timezone.utc).isoformat(timespec='seconds'),
                          key=key, identity=identity, files=files, prefs=prefs))
        print('Baseline saved. Keep before.local.json here. Never send this file.')
        print('Use the enclosed verified ZIP for one private session. Read README for the return steps.')
        return 0
    require(key == base['key'], 'Choose exactly the same original game folder used in Before.')
    checks = dict(gameInputsMatch=identity == base['identity'],
                  savedFilesMatchExceptUnityLogs=files == base['files'],
                  unityPreferencesMatch=prefs == base['prefs'])
    matched = all(checks.values())
    status = 'LOCAL_COMPARISONS_MATCH' if matched else 'REVIEW_CHANGES'
    out = dict(schemaVersion=1, status=status, privateZipSha256=PIN, publicReleaseAdmitted=False,
               independence='Requires confirmation from owner', manualStopVerified=True,
               privateFolderArchived=True, backupFilesMatch=True, profileInputsCompared=count,
               rounds=counts, **checks)
    result = REPORT if matched else HERE / ('review-' + str(time.time_ns()) + '.json')
    record(result, out)
    print(status, result.name)
    for label, ok in checks.items():
        print(label, 'same' if ok else 'changed')
    if not matched:
        print('Check differences privately. Preserve backups. Do not overwrite newer data.')
        print('After can be rerun in this folder if you have intentionally restored your own settings.')
    return 0 if matched else 2


if __name__ == '__main__':
    try:
        sys.exit(main(sys.argv[1] if len(sys.argv) == 2 else ''))
    except Incomplete as e:
        print('Stopped.', e)
    except (OSError, ValueError, AttributeError, KeyError, TypeError, subprocess.SubprocessError,
            RecursionError, zipfile.BadZipFile):
        print('Stopped. A file or record is missing, inaccessible, changed or outside the expected format.')
    sys.exit(1)
