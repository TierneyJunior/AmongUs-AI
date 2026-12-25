"""Process-owned entry point for the helmet. Never installs, patches or owns the game."""
import _winapi
import ctypes
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import stat
import sys
import threading
import time
from uuid import UUID

ROOT = Path(__file__).resolve().parent
KIT = ROOT / 'Runtime'
GAME = ROOT.parent
ENGINE = ROOT / 'Engine'
NET = ENGINE / 'Net/dotnet.exe'
PYTHON = ENGINE / 'Python/python.exe'
PLUGIN = GAME / 'BepInEx/plugins/EHRAI.PrivateHost.dll'
SECONDS = 7200


def digest(path):
    with path.open('rb') as handle:
        return hashlib.file_digest(handle, 'sha256').hexdigest()


def verify(pin=None, *, game=True):
    """The game host has already checked the embedded ledger before starting this process.
    Standalone release checks stream every file, including the model, a second time.
    """
    raw = (ROOT/'Payload.sha256').read_bytes()
    expected = hashlib.sha256(raw).hexdigest()
    receipt = json.loads((ROOT/'install.json').read_bytes())
    if ((pin is not None and pin != expected) or receipt.get('payload') != expected or
            receipt.get('plugin') != digest(PLUGIN) or receipt.get('release') != '1.0.0'):
        raise ValueError('Mismatched plugin or receipt')
    pins = {s[66:]:s[:64] for s in raw.decode('ascii').splitlines()}
    if len(pins) != len(raw.splitlines()) or not 200 <= len(pins) <= 500:
        raise ValueError('Unexpected inventory')
    if pin is None:
        paths = {}
        for file in ROOT.rglob('*'):
            info = file.lstat()
            if info.st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT:
                raise ValueError('Linked content')
            if not stat.S_ISDIR(info.st_mode) and file not in (ROOT/'install.json', ROOT/'Payload.sha256'):
                if info.st_nlink != 1 or not stat.S_ISREG(info.st_mode):
                    raise ValueError('Unexpected file type')
                paths[file.relative_to(ROOT).as_posix()] = digest(file)
        if paths != pins:
            raise ValueError('Unexpected or changed file')
    if digest(KIT/'kit.json') != pins['Runtime/kit.json']:
        raise ValueError('Controller mismatch')
    sys.path[:0] = [str(KIT), str(KIT / 'bot')]
    import safe_copy as copy
    copy.check_kit()
    if game:
        required = copy.profile()['required']
        for name in ('Among Us.exe', 'GameAssembly.dll', 'UnityPlayer.dll', 'BepInEx/plugins/EHR.dll',
                     'Among Us_Data/il2cpp_data/Metadata/global-metadata.dat','msvcp140.dll','vcruntime140.dll'):
            if not (GAME/name).is_file() or copy.digest(GAME/name) != required[name]:
                raise LookupError('Unsupported game build')


def settings(styles, flags):
    import private_orbit
    import private_studio
    if not re.fullmatch('[0-5]{14}', styles) or flags not in ('0','1','2','3'):
        raise ValueError('Invalid preferences')
    names = tuple(private_studio.STYLES)
    return dict(styles={slot:names[int(i)] for slot,i in zip(private_orbit.SEATS, styles, strict=True)},
                remember=bool(int(flags) & 1), replay=bool(int(flags) & 2))


def serve(host, pid, run, folder, mode, prefs, expected_room):
    import game_session as gs
    import start_private as start
    from controller_owner import ControllerOwner, ControllerAlreadyRunning
    from private_match import Operator
    from private_ingame import in_game
    from private_engine import Engine, BUILTIN
    from private_models import local_models
    size = gs.W.DWORD(32768)
    image = ctypes.create_unicode_buffer(size.value)
    gs.ok(gs.image(host, 0, image, ctypes.byref(size)))
    if Path(image.value).resolve() != GAME / 'Among Us.exe' or pid != os.getppid():
        return 16

    def alive():
        return _winapi.WaitForSingleObject(host, 0) == 258

    try:
        identity = start.dependencies(portable=NET)
    except Exception:
        return 11
    engine = None
    try:
        with ControllerOwner():
            if not alive():
                return 16
            if min(gs.memory()) < 1536 << 20 or shutil.disk_usage(folder).free < 768 << 20:
                return 13
            if mode == 'builtin':
                if min(gs.memory()) < 3584 << 20:
                    return 14
                engine = Engine(ENGINE)
                try:
                    engine.start(alive)
                    print('Local CPU model', *engine.layout)
                except Exception as exc:
                    print('Built-in model', type(exc).__name__)
                    return 14
                name = BUILTIN
            elif mode == 'ollama':
                if not local_models():
                    return 15
                name = 'hybrid'
            elif mode == 'silent':
                name = 'off'
            else:
                return 10
            if not alive():
                return 16
            op = Operator(KIT/'build', pid, run, folder/'controller', name, SECONDS, 14,
                          dotnet_path=NET, engine=engine, crew_config=prefs)
            if op.identity != identity:
                return 10
            if mode == 'ollama':
                op.voices = start.VoiceSettings()
            op.memory = gs.memory
            op.session_end = time.monotonic() + SECONDS
            op.host_exited = threading.Event()

            def monitor():
                low = 0
                try:
                    while not op.done.wait(.35):
                        if not alive():
                            op.host_exited.set()
                            op.host_stop('game-exit')
                            return
                        low = low + 1 if min(gs.memory()) < 850 << 20 else 0
                        if low >= 3 or shutil.disk_usage(folder).free < 768 << 20:
                            op.host_stop('resource-limit')
                            return
                        if time.monotonic() >= op.session_end:
                            op.host_stop('time-limit')
                            return
                        if engine and engine.process.poll() is not None:
                            op.host_stop('lifetime-error')
                            return
                except Exception:
                    op.host_stop('lifetime-error')

            watcher = threading.Thread(target=monitor, daemon=True)
            watcher.start()
            try:
                code = in_game(op, startup_seconds=35, expected_room=expected_room)
                if op.stop_reason == 'resource-limit':
                    return 13
                if op.stop_reason == 'lifetime-error':
                    return 14 if engine else 16
                return code
            finally:
                op.submit('stop')
                op.done.set()
                watcher.join(2)
    except ControllerAlreadyRunning:
        return 12
    finally:
        if engine:
            engine.close()


def main():
    if not (sys.flags.isolated and sys.flags.no_site and sys.dont_write_bytecode and
            sys.version_info[:3] == (3,14,11) and Path(sys.executable).resolve() == PYTHON):
        return 11
    if sys.argv[1:] in (['--check'], ['--validate']):
        verify(game=sys.argv[1] == '--check')
        import start_private
        identity = start_private.dependencies(portable=NET)
        config = settings('01234501234501', '0')
        if config['remember'] or config['replay'] or 'tkinter' in sys.modules:
            return 11
        print(json.dumps(dict(status='READY', profile=identity['profile'], protocol=identity['protocol'],
                              python=sys.version.split()[0], gameVerified=sys.argv[1] == '--check')))
        return 0
    pid, run, mode, styles, flags, pin, room = sys.argv[1:]
    expected_room = int(room)
    if expected_room <= 0:
        return 16
    pid, run = int(pid), str(UUID(run))
    if not re.fullmatch('[a-f0-9]{64}', pin) or mode not in ('builtin', 'silent', 'ollama'):
        return 10
    folder = Path(os.environ['LOCALAPPDATA'])/'EHR-AI'/'Cockpit-1'/'Sessions'/run
    folder.mkdir(parents=True, exist_ok=False)
    with (folder/'dropin.log').open('x', encoding='utf8', buffering=1) as log:
        sys.stdout = sys.stderr = log
        code = 10
        try:
            print('Verifying cockpit', mode)
            verify(pin)
            prefs = settings(styles, flags)
            code = 1
            host = _winapi.OpenProcess(0x100000 | 0x1000, False, pid)
            try:
                code = serve(host, pid, run, folder, mode, prefs, expected_room)
            finally:
                _winapi.CloseHandle(host)
        except Exception as exc:
            if code == 10 and isinstance(exc, LookupError):
                code = 17
            import traceback
            where = traceback.extract_tb(exc.__traceback__)[-1]
            print('Stopped', type(exc).__name__, Path(where.filename).name, where.lineno)
        # No machine/user identifiers, paths, room codes, voices, chat or credentials.
        report = dict(schema=1, release='1.0.0', mode=mode, exit=code,
                      installedPayload=pin, publicReleaseAdmitted=False)
        (folder/'readiness.json').write_text(json.dumps(report, indent=2)+'\n', encoding='ascii')
        print('Controller exit', code)
        return code


if __name__ == '__main__':
    sys.exit(main())
