"""Verified private copy for PC 2026.12.1. The selected game is a read-only donor."""
from __future__ import annotations

import ctypes
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import shutil
import stat
import subprocess
from uuid import UUID, uuid4
import winreg

NAME = 'Among Us.exe'
HELPER = 'EHRAI.PrivateHost.dll'
PLUGIN = 'BepInEx/plugins/' + HELPER
KIT = Path(__file__).absolute().parent
ROOT = Path(os.environ['LOCALAPPDATA']) / 'EHR-AI' / 'Cockpit-1'
GAME = ROOT / 'Game'
TASKS = ROOT / 'Sessions'
PROFILE = Path(os.environ['USERPROFILE']) / 'AppData/LocalLow/Innersloth/Among Us'
REGISTRY = r'Software\Innersloth\Among Us'
OWNER = ROOT / 'active-helper.json'
TARGET = 'PC 2026.12.1 / EHR 8.1.2'
SPEC = '1.0.0'
CONFIG = (
    'BepInEx/config/BepInEx.cfg', 'BepInEx/config/com.gurge44.endlesshostroles.cfg',
    'BepInEx/config/at.duikbo.regioninstall.cfg',
    'EHR_DATA/SaveData/DefaultPreset.txt', 'EHR_DATA/SaveData/Options.json',
    'EHR_DATA/RoleColors.json', 'EHR_DATA/template.txt', 'EHR_DATA/BanList.txt',
    'EHR_DATA/BanWords.txt', 'EHR_DATA/DenyName.txt', 'EHR_DATA/Moderators.txt', 'EHR_DATA/WhiteList.txt',
)
OPTIONAL = {'BepInEx/plugins/Mini.RegionInstall.dll', '.doorstop_version', 'OriginalRoleColors.json'}
BOOT = {
    NAME, 'BepInEx/patchers/Il2CppInteropGcFix.dll', 'GameAssembly.dll', 'UnityPlayer.dll', 'baselib.dll', 'UnityCrashHandler64.exe',
    'msvcp140.dll', 'vcruntime140.dll', 'winhttp.dll', 'steam_appid.txt',
    'doorstop_config.ini', 'BepInEx/plugins/EHR.dll',
}
FOREIGN = {'.exe', '.dll', '.com', '.bat', '.cmd', '.ps1', '.vbs', '.pyd', '.scr', '.asi'}


class SetupProblem(Exception):
    pass


def require(value, why):
    if not value:
        raise SetupProblem(why)


def utc():
    return datetime.now(timezone.utc).isoformat(timespec='seconds')


def child(root, name):
    p = PurePosixPath(name)
    require(p.parts and p.as_posix() == name and not p.is_absolute() and '\\' not in name and
            not any(part in ('..', '.') or ':' in part or part != part.strip(' .') and
                    part not in ('.doorstop_version', '.version') for part in p.parts), 'Invalid inventory entry.')
    return root.joinpath(*p.parts)


def plain(path, *, file=False, create=False):
    require(path.is_absolute() and len(path.drive) == 2 and '..' not in path.parts and
            ctypes.windll.kernel32.GetDriveTypeW(path.anchor) == 3, 'Use a local fixed drive.')
    for item in (*reversed(path.parents), path):
        if create and not item.exists():
            item.mkdir()
        details = item.lstat()
        require(not details.st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT,
                'Use a regular folder without links or junctions.')
        if item == path and file:
            require(stat.S_ISREG(details.st_mode) and details.st_nlink == 1, 'Expected a single local file.')
        else:
            require(stat.S_ISDIR(details.st_mode), 'Expected a local directory.')
    return path


def digest(path):
    with plain(path, file=True).open('rb') as f:
        return hashlib.file_digest(f, 'sha256').hexdigest()


def read(path):
    return json.loads(plain(path, file=True).read_text(encoding='utf-8-sig'))


def save(path, info):
    plain(path.parent)
    tmp = path.with_name(uuid4().hex + '.partial')
    with tmp.open('x', encoding='utf-8', newline='\n') as f:
        json.dump(info, f, indent=2, sort_keys=True)
        f.flush()
        os.fsync(f.fileno())
    # Windows rename is exclusive. Do not replace another run's receipt.
    tmp.rename(path)


def copy(source, target, expected=None):
    before = plain(source, file=True).stat()
    plain(target.parent, create=True)
    check = hashlib.sha256()
    with source.open('rb') as src, target.open('xb') as dest:
        for chunk in iter(lambda: src.read(1 << 20), b''):
            check.update(chunk)
            dest.write(chunk)
    sha = check.hexdigest()
    after = source.stat()
    require((expected is None or sha == expected) and digest(target) == sha and
            before.st_size == after.st_size and before.st_mtime_ns == after.st_mtime_ns and
            before.st_ino == after.st_ino, 'A file changed during copy. The original was left alone.')
    return sha


def inventory(directory):
    plain(directory)
    result = {}
    for base, folders, files in os.walk(directory, onerror=lambda e: (_ for _ in ()).throw(e)):
        here = Path(base)
        for part in folders:
            plain(here / part)
        for part in files:
            file = plain(here / part, file=True)
            result[file.relative_to(directory).as_posix()] = file
    return result


def check_kit():
    plain(KIT)
    marker = read(KIT / 'kit.json')
    require(marker.get('release') == SPEC and marker.get('profile') == TARGET and
            marker.get('publicReleaseAdmitted') is False and marker.get('privateMatch') == 5,
            'Wrong controller package.')
    files = marker['files']
    require(len(files) in range(25, 500) and
            {'start_private.py', 'game_session.py', 'safe_copy.py', 'build/candidate.json',
             'bot/private_panel.py', 'game-profile.json'} <= files.keys() and
            (marker.get('edition') == 'cockpit' or 'build/helper/' + HELPER in files),
            'Incomplete controller package.')
    for rel, value in files.items():
        file = child(KIT, rel)
        require(file.is_file() and digest(file) == value, 'Re-extract this kit. Changed file ' + rel)
    require(set(inventory(KIT)) == set(files) | {'kit.json'},
            'Unexpected files. Extract the ZIP into a new empty folder.')
    return marker


def profile():
    data = read(KIT / 'game-profile.json')
    require(data['profile'] == TARGET and BOOT <= data['required'].keys(), 'Wrong game profile.')
    return data


def check_config(game):
    cfg = game / CONFIG[0]
    if not cfg.exists():
        return
    entries = {}
    for line in plain(cfg, file=True).read_text('utf-8-sig').splitlines():
        if not line.startswith((';', '#')) and '=' in line:
            key, val = line.split('=', 1)
            entries.setdefault(key.strip(), []).append(val.strip())
    for key, allowed in [('IL2CPPInteropAssembliesPath', '{BepInEx}'),
                         ('GlobalMetadataPath', '{GameDataPath}/il2cpp_data/Metadata/global-metadata.dat')]:
        require(entries.get(key, [allowed]) == [allowed], 'Use local BepInEx paths in the selected game.')


def game_inputs(game, progress=lambda _: None):
    """Allow-list by release profile. Never import an unlisted plug-in or launcher."""
    game = plain(game)
    data = profile()
    plan = {}
    size = 0
    progress('Checking the game and EHR versions…')
    for name, want in data['required'].items():
        item = child(game, name)
        if name in OPTIONAL and not item.exists():
            continue
        require(item.is_file(), 'The selected game is missing ' + name +
                '. Select a working EHR 8.1.2 installation that has already run once.')
        plain(item, file=True)
        if want:
            require(digest(item) == want, 'This build differs from the tested version in ' + name)
        size += item.stat().st_size
        plan[name] = want
    check_config(game)
    for name in CONFIG:
        source = child(game, name)
        if source.exists():
            size += plain(source, file=True).stat().st_size
            plan[name] = None
    require(0 < size < 5 << 30, 'Unexpected size for this game version.')
    return plan, size


def check_game(progress=lambda _: None, *, helper=False):
    plain(GAME)
    marker = read(ROOT / 'copy.json')
    require(marker['profile'] == TARGET and marker['folder'] == GAME.name, 'Unknown private copy.')
    plan, size = game_inputs(GAME, progress)
    actual = inventory(GAME)
    for name in actual:
        if name == PLUGIN and helper:
            continue
        if Path(name).suffix.lower() in FOREIGN:
            require(name in plan, 'Unexpected executable or plug-in in private copy. Check ' + name)
    for name, sha in marker['frozen'].items():
        if name in CONFIG or plan.get(name):
            continue
        require(name in actual and digest(actual[name]) == sha, 'Private copy changed. Check ' + name)
    return size


def prepare(donor, progress=print):
    donor = plain(donor)
    require(not (ROOT == donor or ROOT.is_relative_to(donor) or donor.is_relative_to(ROOT) or
                 KIT.is_relative_to(donor) or donor.is_relative_to(KIT)), 'Choose a separate read-only source folder.')
    require(not GAME.exists() and not (ROOT / 'copy.json').exists(), 'A private copy already exists.')
    plan, size = game_inputs(donor, progress)
    plain(ROOT, create=True)
    require(shutil.disk_usage(ROOT).free >= size + (3 << 30), 'Free at least 3 GiB beyond the copy size.')
    folder = ROOT / ('preparing-' + uuid4().hex)
    folder.mkdir()
    saved = {}
    for idx, (name, want) in enumerate(plan.items()):
        if idx % 18 == 0:
            progress(f'Creating your private copy  ·  {idx+1} of {len(plan)} files')
        saved[name] = copy(child(donor, name), child(folder, name), want)
    for rel in ('BepInEx/cache', 'BepInEx/patchers', 'BepInEx/config', 'EHR_DATA/SaveData', 'EHR_DATA/UserData'):
        plain(child(folder, rel), create=True)
    # Make a complete, verified folder visible in a single rename.
    plain(folder)
    require(folder.parent == ROOT == GAME.parent and not GAME.exists(), 'Private copy already present.')
    folder.rename(GAME)
    frozen = {rel: sha for rel, sha in saved.items() if rel not in CONFIG and
              (Path(rel).suffix.lower() in FOREIGN or rel in BOOT)}
    save(ROOT / 'copy.json', dict(profile=TARGET, utc=utc(), folder=GAME.name, bytes=size, frozen=frozen))
    return check_game(progress)


def export_preferences(export):
    """Keep the backup mandatory. Avoid showing the entire command and profile path."""
    tool = Path(os.environ['SystemRoot']) / 'System32/reg.exe'
    try:
        result = subprocess.run([str(tool), 'export', 'HKCU\\' + REGISTRY, str(export)],
                                timeout=12, creationflags=subprocess.CREATE_NO_WINDOW,
                                stdout=subprocess.DEVNULL, stderr=subprocess.PIPE)
    except subprocess.TimeoutExpired:
        raise SetupProblem('Windows settings backup timed out after 12 seconds. No game started.') from None
    except OSError as error:
        code = getattr(error, 'winerror', None) or error.errno
        raise SetupProblem(f'Windows could not start the settings backup (error {code}). No game started.') from None
    if result.returncode:
        detail = result.stderr.decode('oem', errors='replace').strip()[:400]
        summary = f'Windows settings backup failed (reg.exe exit {result.returncode}). No game started.'
        raise SetupProblem(summary + ('\n' + detail if detail else ''))
    if not export.is_file() or not export.stat().st_size:
        raise SetupProblem('Windows produced no settings backup. No game started.')
    return digest(export)


def backup(folder):
    """Keep a guest-local restore point. Never put it in the kit or game."""
    folder.mkdir()
    result = {}
    total = 0
    roots = [('profile', PROFILE), ('ehr', GAME / 'EHR_DATA'), ('settings', GAME / 'BepInEx/config')]
    for label, folder_root in roots:
        if not folder_root.exists():
            continue
        for name, file in inventory(folder_root).items():
            total += file.stat().st_size
            require(total <= 512 << 20 and len(result) < 12000, 'Profile backup is larger than expected.')
            # The backup uses names from our own local walk, including Unity's
            # hidden profile files. Keep the stricter kit inventory rules separate.
            relative = file.relative_to(folder_root)
            target = folder / label / relative
            require(relative.as_posix() == name and '..' not in relative.parts and
                    target.is_relative_to(folder / label), 'Unexpected backup path.')
            result[label + '/' + name] = copy(file, target)
    try:
        with winreg.OpenKey(winreg.HKEY_CURRENT_USER, REGISTRY):
            pass
    except FileNotFoundError:
        pass
    else:
        export = folder / 'profile.reg'
        result['profile.reg'] = export_preferences(export)
    save(folder / 'files.json', result)
    return len(result)


def stage(session, run):
    require(not OWNER.exists() and not (GAME / PLUGIN).exists(),
            'Previous helper found. Close the game and use Recover.')
    plugin = KIT / 'build/helper' / HELPER
    sha = digest(plugin)
    require(sha == read(KIT / 'kit.json')['files']['build/helper/' + HELPER], 'Helper version changed.')
    require(TASKS / str(UUID(run)) == session and plain(session), 'Missing session folder.')
    save(OWNER, dict(run=run, sha256=sha, kit=digest(KIT / 'kit.json'), utc=utc(), release=SPEC))
    copy(plugin, GAME / PLUGIN, sha)


def recover():
    """Called under exclusive controller ownership, with all game processes closed."""
    if not OWNER.exists():
        require(not (GAME / PLUGIN).exists(), 'Unidentified helper in the private copy. No changes made.')
        return False
    receipt = read(OWNER)
    run = str(UUID(receipt['run']))
    session = plain(TASKS / run)
    plan = read(session / 'plan.json')
    require(run == receipt['run'] == plan['run_id'] and receipt['release'] == plan['release'] == SPEC and
            receipt.get('kit') == plan['kit'] == digest(KIT / 'kit.json') and plan['privateLocal'] is True and
            plan['publicReleaseAdmitted'] is False and
            receipt['sha256'] == plan['build']['helper'].lower() == digest(KIT / 'build/helper' / HELPER),
            'This session belongs to a different kit. Use the original kit to recover it.')
    require(not (session / 'helper.json').exists(), 'A recovery receipt already exists. No changes made.')
    archive = session / 'retired-helper.bin'
    file = GAME / PLUGIN
    if file.exists():
        require(digest(file) == receipt['sha256'], 'The helper has changed. Recovery left it in place.')
        require(not archive.exists() and file.parent == GAME / 'BepInEx/plugins', 'Recovery conflict.')
        file.rename(archive)
        require(digest(archive) == receipt['sha256'], 'Check the local helper archive.')
    elif archive.exists():
        # A previous close may have finished the first rename before interruption.
        require(digest(archive) == receipt['sha256'], 'The archived helper has changed. No changes made.')
    else:
        require(not (session / 'active.json').exists(), 'Missing helper for a started session. Keep the records.')
    OWNER.rename(session / 'helper.json')
    return True
