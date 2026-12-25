"""Local only. Keep this launcher open until both the controller and the game close."""
import argparse
import json
from pathlib import Path
from queue import Empty, Queue
import os
import shutil
import subprocess
import sys
import threading
from time import monotonic
from uuid import uuid4

if __name__ == '__main__':
    if (sys.platform != 'win32' or sys.version_info[:2] != (3, 13) or sys.maxsize <= 2**32
            or not sys.flags.isolated or not sys.flags.no_site or not sys.dont_write_bytecode):
        sys.exit('Use START.cmd with 64-bit Python 3.13 on Windows.')
    sys.path.insert(0, str(Path(__file__).absolute().parent))
    # Some consoles cannot render typographic punctuation.
    if sys.stdout:
        sys.stdout.reconfigure(errors='replace', line_buffering=True)
    if sys.stderr:
        sys.stderr.reconfigure(errors='replace', line_buffering=True)

import safe_copy as copy
from safe_copy import GAME, HELPER, KIT, OWNER, PLUGIN, SPEC, TARGET, TASKS, SetupProblem, require
from game_session import Host, idle, memory, preflight

MODELS = ('hybrid', 'qwen3:0.6b', 'qwen3:4b', 'off')


class VoiceSettings:
    """Opt-in local choices, outside both the kit and the game copy."""
    path = copy.ROOT / 'voice-settings.json'

    def read(self):
        try:
            if not self.path.exists():
                return None
            if copy.plain(self.path, file=True).stat().st_size <= 2048:
                data = copy.read(self.path)
                return data if type(data) is dict else {}
        except (OSError, SetupProblem, ValueError, RecursionError):
            pass
        return {}

    def save(self, value):
        temp = self.path.with_name(uuid4().hex + '.partial')
        try:
            copy.plain(self.path.parent)
            if self.path.exists():
                copy.plain(self.path, file=True)
            with temp.open('x', encoding='utf-8') as f:
                json.dump(value, f, indent=2, sort_keys=True)
                f.flush()
                os.fsync(f.fileno())
            temp.replace(self.path)
            return self.read() == value
        except (OSError, SetupProblem):
            return False


def dependencies(*, portable=None):
    if portable is None:
        import tkinter
    import private_cinema
    import private_match
    import private_panel
    import ollama_client
    install = portable or shutil.which('dotnet')
    require(install, 'Install the Microsoft .NET 8 x64 runtime and open a new launcher.')
    listing = subprocess.check_output([install, '--list-runtimes'], timeout=10,
                                      creationflags=subprocess.CREATE_NO_WINDOW).decode(errors='replace')
    require(any(line.startswith('Microsoft.NETCore.App 8.0.') for line in listing.splitlines()),
            'The controller needs the Microsoft .NET 8 x64 runtime.')
    identity = private_match.inspect_build(KIT / 'build')
    require(identity['profile'] == TARGET and identity['protocol'] == 5, 'Unmatched host and controller.')
    return identity


def available():
    require(not OWNER.exists() and not (GAME / PLUGIN).exists(),
            'Quit the previous private game. Start its original kit and choose Recover.')


def ready(donor, minutes, model, trial, progress, identity):
    progress('Checking available memory and local game ports…')
    before = preflight(trial=trial)
    if OWNER.exists():
        # Called only for an explicit launch while holding ControllerOwner.
        # Check the game and original session before archiving anything.
        require(donor is None and GAME.exists(), 'Use Recover in the previous kit first.')
        copy.check_game(progress, helper=True)
        progress('Verifying the interrupted session…')
        idle()
        copy.recover()
    available()
    if not GAME.exists():
        require(donor, 'Choose an existing PC 2026.12.1 / EHR 8.1.2 game folder to copy.')
        copy.prepare(donor, progress)
    else:
        require(donor is None, 'A private copy already exists. Leave the source field empty.')
        copy.check_game(progress)
    progress('Saving your Unity profile and EHR settings…')
    run = str(uuid4())
    folder = copy.plain(TASKS, create=True) / run
    folder.mkdir()
    snaps = copy.backup(folder / 'before')
    seconds = minutes * 60 - 120
    copy.save(folder / 'plan.json', dict(release=SPEC, build=identity, kit=copy.digest(KIT / 'kit.json'),
              utc=copy.utc(), run_id=run, copied=snaps, preflight=before, privateLocal=True, map='The Skeld',
              mode='Classic', model=model, botCount='manual', capacity='reported by host', trial=trial,
              playSeconds=seconds, exitSeconds=120, publicReleaseAdmitted=False))
    return Host(folder, run, seconds, trial=trial), model


def choose(identity):
    """All lasting actions require an explicit click. Validation and copying never block Tk."""
    import tkinter as tk
    from tkinter import filedialog, messagebox, ttk
    root = tk.Tk()
    root.title('EHR AI  •  Beta preview')
    root.configure(bg='#101824', padx=24, pady=22)
    root.geometry('710x550')
    root.minsize(690, 510)
    root.option_add('*Font', ('Segoe UI', 10))
    root.grid_columnconfigure(0, weight=1)
    dark, muted, accent = '#101824', '#b9c8d8', '#6de0c0'
    def label(parent, value, size=10, tint='#f1f6fc', strong=False, **kwargs):
        return tk.Label(parent, text=value, anchor='w', justify='left', bg=parent['bg'], fg=tint,
                        font=('Segoe UI Semibold' if strong else 'Segoe UI', size), padx=0, pady=0, **kwargs)
    def button(parent, value, command, primary=False):
        return tk.Button(parent, text=value, command=command, cursor='hand2', borderwidth=0, relief='flat',
            bg=accent if primary else '#344459', fg=dark if primary else '#f1f6fc', padx=14, pady=7,
            activebackground='#adf4e2', activeforeground=dark, font=('Segoe UI Semibold', 10))

    head = tk.Frame(root, bg=dark)
    head.grid(row=0, sticky='w')
    root.orbital = tk.PhotoImage(master=root, file=str(KIT / 'Orbital-icon.png')).subsample(20)
    root.iconphoto(True, root.orbital)
    root.brand = tk.PhotoImage(master=root, file=str(KIT / 'EHR-AI.png')).subsample(17)
    tk.Label(head, image=root.brand, bg=dark, borderwidth=0).pack(side='left', padx=(0, 12))
    label(head, 'Local Classic', 18, strong=True).pack(side='left')
    label(root, f'{SPEC}     •     {TARGET}     •     The Skeld', 10, accent).grid(row=1, sticky='w', pady=(1, 15))
    card = tk.Frame(root, bg='#1b2736', padx=14, pady=12)
    card.grid(row=2, sticky='ew')
    card.grid_columnconfigure(0, weight=1)
    existing = GAME.exists()
    source = tk.StringVar(value=str(GAME) if existing else '')
    title = 'Your separate game copy' if existing else 'Select an installed EHR game to copy'
    label(card, title, 11, strong=True).grid(row=0, columnspan=2, sticky='w')
    entry = ttk.Entry(card, textvariable=source, state='readonly')
    entry.grid(row=1, column=0, sticky='ew', pady=6)
    def select():
        path = filedialog.askdirectory(parent=root, title='Select the folder containing Among Us.exe', mustexist=True)
        if path:
            source.set(str(Path(path)))
    browse = button(card, 'Choose…', select)
    if not existing:
        browse.grid(row=1, column=1, padx=(8, 0))
    label(card, 'The original stays in place. Unity saves use the same Windows profile.', 9, muted).grid(
        row=2, columnspan=2, sticky='w')
    options = tk.Frame(root, bg=dark)
    options.grid(row=3, sticky='ew', pady=(15, 10))
    model = tk.StringVar(value=MODELS[0])
    minutes = tk.StringVar(value='60')
    widgets = []
    for caption, var, values, width in [('Local model', model, MODELS, 14), ('Session minutes', minutes, [30, 60, 90, 120], 5)]:
        label(options, caption, strong=True).pack(side='left', padx=(0, 8))
        choice = ttk.Combobox(options, textvariable=var, values=values, width=width, state='readonly')
        choice.pack(side='left', padx=(0, 24))
        widgets.append(choice)
    label(root, 'Use Play → Local and host Classic. Tell other players that AI guests will join.\n'
                'The last two minutes are for quitting. The private game closes at the limit.', 10, muted,
                wraplength=570).grid(row=4, sticky='w')
    agree = tk.BooleanVar()
    confirm = tk.Checkbutton(root, text='I will host a private Local game only.', variable=agree, padx=6,
        font=('Segoe UI Semibold', 10), fg='#ffffff', bg=dark, activebackground=dark, activeforeground=accent,
        selectcolor='#28495b', cursor='hand2', anchor='w')
    confirm.grid(row=5, sticky='w', pady=(10, 7))
    hint = 'Open Edit → EHR-AI in your lobby. Only you can add AI guests.'
    missing = 'Select the game folder and confirm private Local play first.'
    status = label(root, hint, 10, muted, wraplength=570, height=2)
    status.grid(row=6, sticky='ew')
    def selected(*_):
        if agree.get() and source.get() and status.cget('text') == missing:
            status.configure(text=hint, fg=muted)
    agree.trace_add('write', selected)
    source.trace_add('write', selected)
    actions = tk.Frame(root, bg=dark)
    root.grid_rowconfigure(7, weight=1)
    actions.grid(row=7, sticky='sew', pady=(8, 0))
    running, closing = False, False
    result = []
    messages = Queue()
    def update_state():
        try:
            while True:
                code, data = messages.get_nowait()
                if code == 'progress':
                    status.configure(text=data, fg=accent)
                elif code == 'error':
                    if closing:
                        root.destroy()
                        return
                    summary = data.splitlines()[0]
                    if len(summary) > 85:
                        summary = 'Setup stopped. Check the error details before retrying.'
                    status.configure(text=summary, fg='#ffac98')
                    # The inline label has just two lines. Show details on the UI thread.
                    messagebox.showerror('EHR AI | Setup stopped', data, parent=root)
                    unlock()
                elif code == 'recovered':
                    status.configure(text=data, fg=accent)
                    unlock()
                    if closing:
                        root.destroy()
                        return
                else:
                    if not closing:
                        result.append(data)
                    root.destroy()
                    return
        except Empty:
            root.after(140, update_state)

    def unlock():
        nonlocal running
        running = False
        for widget in [confirm, play, recover, browse, profiles, archive]:
            widget.configure(state='normal')
        for w in widgets:
            w.configure(state='readonly')

    def start(recovery=False):
        nonlocal running
        if running:
            return
        if not recovery and (not agree.get() or not source.get()):
            status.configure(text=missing, fg='#ffca80')
            return
        running = True
        for w in [confirm, play, recover, browse, profiles, archive, *widgets]:
            w.configure(state='disabled')
        donor = Path(source.get()) if source.get() and not existing else None
        length, selected = int(minutes.get()), model.get()
        def progress(detail):
            messages.put(('progress', detail))
        def work():
            try:
                if recovery:
                    idle(recovery=True)
                    found = copy.recover()
                    messages.put(('recovered', 'The previous helper was archived.' if found else 'No helper needs recovery.'))
                else:
                    messages.put(('ready', ready(donor, length, selected, False, progress, identity)))
            except Exception as exc:
                messages.put(('error', str(exc) or type(exc).__name__))
        threading.Thread(target=work, name='private-copy').start()

    def close():
        nonlocal closing
        if not running:
            root.destroy()
        else:
            closing = True
            root.title('Closing after the current copy finishes…')
    recover = button(actions, 'Recover', lambda: start(True))
    recover.pack(side='left')
    from private_orbit import settings
    def replays():
        files = sorted(TASKS.glob('*/controller/replay-*.html'),key=lambda f:f.stat().st_mtime)
        if files:
            import os
            os.startfile(str(files[-1].parent))
        else:
            from tkinter import messagebox
            messagebox.showinfo('Replays','Enable replays in Crew, finish a match and close the session first.',parent=root)
    profiles = button(actions, 'Crew', lambda: settings(root))
    profiles.pack(side='left', padx=5)
    archive = button(actions, 'Replays', replays)
    archive.pack(side='left')
    play = button(actions, 'Launch private game' if existing else 'Copy and launch', start, True)
    play.pack(side='right')
    root.protocol('WM_DELETE_WINDOW', close)
    update_state()
    root.mainloop()
    return result[0] if result else None


def supervise(host, model, console, identity, *, ingame=False):
    from private_match import Operator
    from private_panel import console as prompt, interface
    print('Session', host.folder)
    print('Choose Play, then Local. Host Classic on The Skeld. Keep this window open.')
    print('Open Edit → helmet in the lobby.' if ingame else 'Manage guests in the separate controller.')
    print('End the AI session and quit the game. Keep this window open until cleanup finishes.')
    run = host.run
    op = None
    result = 1
    recovered = False
    stop = threading.Event()
    try:
        copy.stage(host.folder, run)
        host.launch(identity['helper'].lower(), ingame=ingame)
        op = Operator(KIT / 'build', host.pid, run, host.folder / 'controller', model, host.seconds, 14)
        op.memory = memory
        if ingame:
            op.voices = VoiceSettings()
        require(op.identity == identity, 'The controller changed during startup.')
        op.session_end = host.soft
        op.host_exited = host.exited
        def monitor():
            while not stop.wait(.2):
                if host.exited.is_set() or host.limit.is_set():
                    op.host_stop(host.cause)
                    return
        watcher = threading.Thread(target=monitor, name='private-stop', daemon=True)
        watcher.start()
        if ingame:
            from private_ingame import in_game
            import private_studio
            result = private_studio.spectate(op,in_game) if private_studio.WATCH else in_game(op)
        else:
            result = (prompt if console else interface)(op)
        if result:
            print(op.current.get('problem') or 'Check the controller record.', file=sys.stderr, flush=True)
        if not host.exited.is_set():
            if not result:
                print('Guests stopped.')
            print('Quit the private game to finish cleanup.')
        warned = False
        while not host.exited.wait(.3):
            if host.limit.is_set() and not warned:
                print('Session limit reached. Quit the game now.')
                warned = True
    finally:
        stop.set()
        if op:
            op.submit('stop')
        terminal = host.close()
        try:
            idle(recovery=True)
            recovered = copy.recover()
        finally:
            terminal.update(helperArchived=recovered, stage=op.current['stage'] if op else 'not-started',
                            controllerResult=result)
            copy.save(host.folder / 'terminal.json', terminal)
            print('Private session', terminal)
    require(recovered and not host.error and host.exit_code == 0 and not host.forced,
            'Unexpected private game exit. Check the session record before playing again.')
    require(result == 0, 'The controller stopped before the lobby opened.' if not op.out.exists()
            else 'Cleanup needs review. Check controller/cleanup.json in this session.')
    return 0


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    action = parser.add_mutually_exclusive_group()
    for option in ('check', 'check-kit', 'prepare', 'play', 'recover'):
        action.add_argument('--' + option, action='store_true')
    parser.add_argument('--source', type=Path, help='Local, read-only source for the first copy')
    parser.add_argument('--model', choices=MODELS, default=MODELS[0])
    view = parser.add_mutually_exclusive_group()
    view.add_argument('--console', action='store_true')
    view.add_argument('--panel', action='store_true', help='Use the optional desktop controller instead of Edit')
    view.add_argument('--ingame', action='store_true', help='Run from the controls in your private Local room')
    parser.add_argument('--trial', action='store_true', help='28 minutes of play and two for exit')
    parser.add_argument('--minutes', type=int, choices=(30, 60, 90, 120), default=60)
    parser.add_argument('--confirm-private-local', action='store_true')
    args = parser.parse_args()
    print('EHR AI', SPEC, '|', TARGET, '| The Skeld, Classic, Local')
    copy.check_kit()
    sys.path.insert(0, str(KIT / 'bot'))
    if args.check_kit:
        # Package checks do not inspect a game, acquire a session or prepare a copy.
        print('Package OK', dependencies())
        return 0
    from controller_owner import ControllerOwner
    with ControllerOwner():
        if args.recover:
            idle(recovery=True)
            print('Helper archived.' if copy.recover() else 'No recovery needed.')
            return 0
        identity = dependencies()
        if args.check:
            available()
            print('Environment', preflight(trial=args.trial))
            if args.source:
                print('Source size in bytes', copy.game_inputs(args.source, print)[1])
            else:
                require(GAME.exists(), 'No private game. Choose a source folder in START.cmd.')
                print('Private copy size in bytes', copy.check_game(print))
            print('Package OK', identity)
            return 0
        if args.prepare:
            require(args.source, 'Select the installed game with --source.')
            available()
            preflight(trial=args.trial)
            print('Verified private copy', GAME, copy.prepare(args.source))
            return 0
        if args.play:
            require(args.confirm_private_local, 'Confirm private Local play with --confirm-private-local.')
            choice = ready(args.source, 30 if args.trial else args.minutes, args.model, args.trial, print, identity)
        else:
            require(len(sys.argv) == 1, 'Use --play to select a command-line session.')
            choice = choose(identity)
        if choice:
            return supervise(*choice, args.console, identity, ingame=not (args.panel or args.console))
    return 0


if __name__ == '__main__':
    try:
        sys.exit(main())
    except (Exception, KeyboardInterrupt) as error:
        print('Unable to complete this session.', str(error) or type(error).__name__)
        if not sys.stderr:
            import ctypes
            ctypes.windll.user32.MessageBoxW(None, str(error) or type(error).__name__, 'EHR AI | Private game', 0x30)
        sys.exit(1)
