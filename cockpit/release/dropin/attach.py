"""Optional in-game entry. Own the guests only, never the game or its files."""
import _winapi
import ctypes
import hashlib
import json
import os
from pathlib import Path
import shutil
import sys
import threading
import time
import traceback
from uuid import UUID

ROOT = Path(__file__).resolve().parent
KIT = ROOT / 'Runtime'
GAME = ROOT.parent
PIN = '1174de0ee6c39c2b5ee2ce814e6bd590d85002b267a514f9b540946e2fe4b185'


def verify():
    raw = (KIT / 'kit.json').read_bytes()
    if hashlib.sha256(raw).hexdigest() != PIN:
        raise ValueError('Use the matching beta.4 runtime')
    files = json.loads(raw)['files']
    if {p.relative_to(KIT).as_posix() for p in KIT.rglob('*') if p.is_file()} != set(files) | {'kit.json'}:
        raise ValueError('Unexpected runtime files')
    for name, expected in files.items():
        path = KIT / name
        if not path.resolve().is_relative_to(KIT) or hashlib.sha256(path.read_bytes()).hexdigest() != expected:
            raise ValueError('Runtime mismatch ' + name)
    sys.path[:0] = [str(KIT), str(KIT / 'bot')]
    import safe_copy as copy
    copy.check_kit()
    required = copy.profile()['required']
    for name in ('Among Us.exe', 'GameAssembly.dll', 'UnityPlayer.dll', 'BepInEx/plugins/EHR.dll',
                 'Among Us_Data/il2cpp_data/Metadata/global-metadata.dat'):
        if copy.digest(GAME / name) != required[name]:
            raise ValueError('Unsupported build ' + name)


def profiles(alive):
    import tkinter as tk
    import private_orbit
    root = tk.Tk()
    root.title('EHR AI')
    root.geometry('1x1')
    try:
        private_orbit.settings(root)
        win = next(w for w in root.winfo_children() if isinstance(w, tk.Toplevel))
        deadline = time.monotonic() + 300
        def check():
            if not alive() or time.monotonic() >= deadline:
                win.destroy()
            else:
                win.after(350, check)
        win.after(350, check)
        root.wait_window(win)
    finally:
        root.destroy()


def serve(host, pid, run, folder, advanced):
    import game_session as gs
    import start_private as start
    from controller_owner import ControllerOwner, ControllerAlreadyRunning
    from private_match import Operator
    from private_ingame import in_game
    import private_studio
    size = gs.W.DWORD(32768)
    image = ctypes.create_unicode_buffer(size.value)
    gs.ok(gs.image(host, 0, image, ctypes.byref(size)))
    if Path(image.value) != GAME / 'Among Us.exe' or pid != os.getppid():
        raise ValueError('Mismatched host')
    def alive():
        return _winapi.WaitForSingleObject(host, 0) == 258
    try:
        identity = start.dependencies()
    except Exception:
        traceback.print_exc()
        return 11
    try:
        with ControllerOwner():
            if advanced:
                profiles(alive)
            if not alive():
                return 0
            if min(gs.memory()) < 1536 << 20 or shutil.disk_usage(folder).free < 768 << 20:
                return 13
            op = Operator(KIT/'build', pid, run, folder/'controller', 'hybrid', 7200, 14)
            if op.identity != identity:
                raise ValueError('Build changed')
            op.voices = start.VoiceSettings()
            op.memory = gs.memory
            op.session_end = time.monotonic() + 7200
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
                except Exception:
                    op.host_stop('lifetime-error')
            watcher = threading.Thread(target=monitor, daemon=True)
            watcher.start()
            try:
                return private_studio.spectate(op, in_game) if private_studio.WATCH else in_game(op)
            finally:
                op.submit('stop')
                op.done.set()
                watcher.join(2)
    except ControllerAlreadyRunning:
        return 12


def main():
    if not (sys.flags.isolated and sys.flags.no_site and sys.dont_write_bytecode):
        return 11
    if sys.argv[1:] == ['--check']:
        verify()
        import start_private
        print(start_private.dependencies())
        return 0
    pid, run, mode = sys.argv[1:]
    pid, run = int(pid), str(UUID(run))
    folder = Path(os.environ['LOCALAPPDATA'])/'EHR-AI'/'Beta-20261201'/'Sessions'/run
    folder.mkdir(parents=True, exist_ok=False)
    with (folder/'dropin.log').open('x', encoding='utf8', buffering=1) as log:
        sys.stdout = sys.stderr = log
        code = 10
        try:
            print('Checking private Local drop-in', pid, mode)
            verify()
            code = 1
            host = _winapi.OpenProcess(0x100000 | 0x1000, False, pid)
            try:
                code = serve(host, pid, run, folder, mode == 'profiles')
            finally:
                _winapi.CloseHandle(host)
        except Exception:
            traceback.print_exc()
        print('Controller exit', code)
        return code


if __name__ == '__main__':
    sys.exit(main())
