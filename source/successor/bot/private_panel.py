"""Private Classic mode of the Windows panel. Keep Tk and game I/O on separate threads."""
import argparse
import ctypes
from ctypes import wintypes as W
import json
from pathlib import Path
import struct
import sys
import threading
from time import monotonic
from uuid import UUID, uuid4

from controller_owner import ControllerOwner, ControllerAlreadyRunning
from private_match import MODELS, Operator, TARGET


def _lobby_sample(pid, run_id):
    """Read only the room header. Never create a map on a client looking for a game."""
    kernel = ctypes.WinDLL('kernel32', use_last_error=True)
    kernel.OpenFileMappingW.argtypes = [W.DWORD, W.BOOL, W.LPCWSTR]
    kernel.OpenFileMappingW.restype = W.HANDLE
    kernel.MapViewOfFile.argtypes = [W.HANDLE, W.DWORD, W.DWORD, W.DWORD, ctypes.c_size_t]
    kernel.MapViewOfFile.restype = ctypes.c_void_p
    kernel.UnmapViewOfFile.argtypes = [ctypes.c_void_p]
    kernel.CloseHandle.argtypes = [W.HANDLE]
    kernel.GetTickCount64.restype = ctypes.c_uint64
    handle = kernel.OpenFileMappingW(4, False, fr'Local\EhrAiRoom5-{pid}-{UUID(run_id).hex}')
    if not handle:
        return None
    try:
        view = kernel.MapViewOfFile(handle, 4, 0, 0, 128)
        if not view:
            return None
        try:
            sequence, tick, process, version, host, seats, occupied, phase = struct.unpack(
                '<qqiiiiii', ctypes.string_at(view, 40))
            # SessionMap v5 puts the session after RoomMembers. Skip the member IDs.
            session = ctypes.c_int64.from_address(view + 120).value
            if (sequence > 0 and not (sequence & 1) and process == pid and version == 5 and host >= 0 and
                    session > 0 and tick > 0 and
                    phase == 1 and 1 <= occupied <= seats <= 15 and 0 <= kernel.GetTickCount64() - tick <= 250 and
                    sequence == ctypes.c_int64.from_address(view).value):
                return occupied, seats, host, session, tick
            return ()
        finally:
            kernel.UnmapViewOfFile(view)
    finally:
        kernel.CloseHandle(handle)


def _room_header(pid, run_id):
    sample = _lobby_sample(pid, run_id)
    return sample[:2] if sample else sample


def read_lobby(pid, run_id):
    return _room_header(pid, run_id) or None


class _LobbyReady:
    """The first lobby publication can precede a stall during scene loading."""
    def __init__(self):
        self.room = None
        self.first = self.last = 0

    def update(self, sample):
        if not sample:
            self.room = None
            return False
        room, tick = sample[:-1], sample[-1]
        # Both UIs poll about every 300 ms. Only count time the publisher advances.
        if room != self.room or not 0 <= tick - self.last <= 500:
            self.room, self.first = room, tick
        self.last = tick
        return tick - self.first >= 750


def _end_wait(op, *, expired=False):
    # No controller thread owns this path. Finish both signals so a later game
    # exit can close the failed panel and let the launcher archive the helper.
    op.stop.set()
    if expired:
        op.publish(dict(stage='failed', problem='No compatible lobby detected in ten minutes. Quit the game to finish cleanup.'))
    else:
        op.publish(dict(stage='stopped', notice='Session closed before any guests joined.'))
    op.done.set()
    return int(expired)


def interface(op):
    import tkinter as tk
    from tkinter import ttk
    colors = dict(bg='#101824', card='#1b2736', border='#35455a', text='#f1f6fc', muted='#aebfd3',
                  accent='#6de0c0', accent_bg='#163e3a', warn='#ffca80', danger='#ff968d', down='#6c7b8b')
    root = tk.Tk()
    root.title('EHR AI  •  Private Classic')
    root.geometry('684x590')
    root.minsize(620, 530)
    root.configure(bg=colors['bg'])
    root.option_add('*Font', ('Segoe UI', 10))
    style = ttk.Style(root)
    style.theme_use('clam')
    style.configure('Treeview', background=colors['card'], fieldbackground=colors['card'],
                    foreground=colors['text'], borderwidth=0, rowheight=25, font=('Segoe UI', 10))
    style.map('Treeview', background=[('selected', '#304f65')])
    style.configure('Treeview.Heading', background=colors['border'], foreground=colors['text'],
                    borderwidth=0, font=('Segoe UI Semibold', 9), relief='flat', padding=4)
    style.map('Treeview.Heading', background=[('active', colors['border'])])
    style.configure('TCombobox', padding=4)
    style.configure('TSpinbox', padding=4)
    style.configure('Vertical.TScrollbar', arrowcolor=colors['muted'], background=colors['border'],
                    troughcolor=colors['card'], borderwidth=0)

    def box(parent, *, pad=0, shade='bg'):
        return tk.Frame(parent, bg=colors[shade], padx=pad, pady=pad)

    def message(parent, text='', size=10, tone='text', bold=False):
        return tk.Label(parent, text=text, bg=parent['bg'], fg=colors[tone], anchor='w', justify='left',
                        font=('Segoe UI Semibold' if bold else 'Segoe UI', size), padx=0, pady=0)

    def button(parent, label, command, strong=False, stop=False):
        return tk.Button(parent, text=label, command=command, cursor='hand2', borderwidth=0, relief='flat',
                         highlightthickness=0, bg=colors['accent' if strong else 'border'],
                         fg=colors['bg' if strong else 'danger' if stop else 'text'], padx=15, pady=6,
                         activebackground=colors['text'], activeforeground=colors['bg'],
                         disabledforeground=colors['down'], font=('Segoe UI Semibold', 10))

    outer = box(root, pad=18)
    outer.pack(fill='both', expand=True)
    top = box(outer)
    top.pack(fill='x')
    art = Path(__file__).resolve().parents[1] / 'Orbital-icon.png'
    if not art.exists():
        art = art.parent / 'private_alpha' / art.name
    if art.is_file():
        root.orbital = tk.PhotoImage(master=root, file=str(art)).subsample(32)
        root.iconphoto(True, root.orbital)
        tk.Label(top, image=root.orbital, bg=top.cget('bg'), borderwidth=0).pack(side='left', padx=(0, 8))
    message(top, 'EHR AI', 19, bold=True).pack(side='left')
    message(top, '   /   Private Classic', 13, 'muted').pack(side='left', pady=(6, 0))
    state = message(top, 'WAITING', 10, 'accent', True)
    state.pack(side='right')
    subtitle = message(outer, f'The Skeld   •   {TARGET}   •   Private Local only', 10, 'muted')
    subtitle.pack(fill='x', pady=(1, 11))
    totals = box(outer, pad=10, shade='card')
    totals.pack(fill='x')
    occupancy = message(totals, 'Create a Local lobby on The Skeld.', 12, 'text', True)
    occupancy.pack(side='left')
    count = message(totals, '', 10, 'accent', True)
    count.pack(side='right')
    bar = box(outer)
    bar.pack(fill='x', pady=(12, 9))
    quantity = tk.StringVar(value='1')
    total = ttk.Spinbox(bar, from_=1, to=14, increment=1, width=4, textvariable=quantity, state='readonly')
    total.pack(side='left')
    add = button(bar, 'Add AI', lambda: op.submit('add ' + quantity.get()), True)
    add.pack(side='left', padx=(8, 0))
    def remove_selected():
        if roster.selection():
            op.submit('remove ' + roster.selection()[0])
    remove = button(bar, 'Remove selected', remove_selected)
    remove.pack(side='left', padx=8)
    clear = button(bar, 'Remove all AI', lambda: op.submit('remove all'))
    clear.pack(side='left')
    seat_target = 15
    seats = button(bar, 'Set 15 seats', lambda: op.submit(f'seats {seat_target}'))
    seats.pack(side='right')
    table = box(outer)
    table.pack(fill='both', expand=True)
    roster = ttk.Treeview(table, columns=('label', 'status', 'seen', 'gen'), show='headings',
                          height=6, selectmode='browse')
    for key, title, width in [('label', 'AI guest', 120), ('status', 'Connection', 175),
                              ('seen', 'Host confirmed', 128), ('gen', 'Session', 80)]:
        roster.column(key, width=width, minwidth=70, anchor='w')
        roster.heading(key, text=title, anchor='w')
    scrollbar = ttk.Scrollbar(table, orient='vertical', command=roster.yview)
    roster.configure(yscrollcommand=scrollbar.set)
    scrollbar.pack(side='right', fill='y')
    roster.pack(fill='both', expand=True)
    modelbar = box(outer, shade='card', pad=8)
    modelbar.pack(fill='x', pady=(12, 5))
    message(modelbar, 'Local model', 10, 'text', True).pack(side='left', padx=(0, 8))
    model = tk.StringVar(value=op.model)
    combo = ttk.Combobox(modelbar, textvariable=model, values=['off', *MODELS], width=13, state='readonly')
    combo.pack(side='left')
    combo.bind('<<ComboboxSelected>>', lambda _: op.submit('language ' + model.get()))
    worker = message(modelbar, 'Local decisions available', 9, 'muted')
    worker.pack(side='right')
    limits = message(outer, 'Classic roles are experimental. Verify individual settings before play.', 9, 'warn')
    limits.pack(fill='x', pady=(3, 5))
    notice = message(outer, '', 10)
    notice.configure(height=2, wraplength=588)
    notice.pack(fill='x')

    controls = box(outer)
    controls.pack(fill='x', pady=(6, 0))
    start = button(controls, 'Start', lambda: op.submit('start'), True)
    start.pack(side='left')
    pause = button(controls, 'Pause', lambda: op.submit('pause'))
    pause.pack(side='left', padx=8)
    resume = button(controls, 'Resume', lambda: op.submit('resume'))
    resume.pack(side='left')
    stop = button(controls, 'Stop', lambda: op.submit('stop'), stop=True)
    stop.pack(side='right')
    clock = message(controls, '', 9, 'muted')
    clock.pack(side='right', padx=12)
    started = None
    ran = closing = False
    opened = monotonic()
    lobby_ready = _LobbyReady()

    def close():
        nonlocal closing
        closing = True
        op.submit('stop')
        if started is None and not op.done.is_set():
            _end_wait(op)
        if op.done.is_set():
            root.destroy()
    root.protocol('WM_DELETE_WINDOW', close)

    def refresh():
        nonlocal started, ran, seat_target
        game_exit = getattr(op, 'host_exited', None)
        if not started and op.stop.is_set() and op.current.get('stage') == 'connecting':
            _end_wait(op)
        if (closing or game_exit and game_exit.is_set()) and op.done.is_set():
            root.destroy()
            return
        waiting = 'Starting game'
        if not started and not op.stop.is_set():
            sample = _lobby_sample(op.config.private_host_pid, op.config.run_id)
            if sample:
                waiting = 'Checking lobby'
                occupancy.config(text='Waiting for steady updates from the Local game…')
            elif sample is not None:
                waiting = 'Waiting for lobby'
                occupancy.config(text='Host helper ready. Create a Local lobby on The Skeld.')
            else:
                occupancy.config(text='Loading EHR and the private host helper…')
            if monotonic() - opened > 600:
                _end_wait(op, expired=True)
            elif lobby_ready.update(sample) and not op.stop.is_set():
                started = monotonic()
                threading.Thread(target=op.work, name='local-controller').start()
        s = op.current
        phase = s['stage']
        playing = phase == 'running'
        active = phase in ('paused', 'running') and not op.stop.is_set()
        ran |= playing
        state.config(text=(phase if started or phase in ('failed', 'stopped') else waiting).upper(),
                     fg=colors['danger' if phase == 'failed' else 'accent'])
        lobby = active and s.get('lobby') and not s.get('batch')
        if active:
            occupancy.config(text=f"{s['phase'].capitalize()}    {s['occupied']} / {s['capacity']} seats")
            space = f"{s['free']} free" if s['lobby'] else "Joining closed"
            count.config(text=f"{s['active']} AI active   ·   {s['pending']} pending   ·   {space}")
            for key in roster.get_children():
                if key not in s['slots']:
                    roster.delete(key)
            for slot, f in s['slots'].items():
                values = (f['label'], f['state'].replace('-', ' ').capitalize(),
                          'Yes' if f['active'] else 'No', f['generation'] or '—')
                if roster.exists(slot):
                    roster.item(slot, values=values)
                else:
                    roster.insert('', 'end', iid=slot, values=values)
            w = s['model']
            mode = 'Rules only' if w['model'] == 'local-rules' else w['model']
            if w['backoff'] or w['route_backoff']:
                mode += ' resting'
            trips = 'destination' if w['route_choices'] == 1 else 'destinations'
            speech = 'reply' if w['used'] == 1 else 'replies'
            detail = (f"{mode}   ·   {w['route_choices']} {trips}   ·   {w['used']} {speech}"
                      if w['model'] != 'local-rules' else 'Rules only   ·   No chat')
            worker.config(text=detail)
            if s['role_warnings']:
                limits.config(text='A guest is waiting for supported role information.')
            else:
                limits.config(text='Classic roles are experimental. Verify individual settings before play.')
        elif phase in ('failed', 'stopped'):
            count.config(text='')
            occupancy.config(text='Stopped' if phase == 'stopped' else 'Check the private game and cleanup record.')
            roster.delete(*roster.get_children())
        ready = active and not s.get('batch') and s.get('active', 0) > 0 and not s.get('pending')
        resizable = (lobby and not playing and s['capacity'] in (10, 15) and s['occupied'] == 1
                     and not s['slots'] and not s['pending'])
        seat_target = 10 if s.get('capacity') == 15 else 15
        seats.config(text=f'Set {seat_target} seats')
        allowed = [(start, ready and not ran), (pause, active and (playing or s.get('batch'))),
                   (resume, ready and ran and not playing), (add, lobby and not s.get('pending') and s.get('free', 0) > 0),
                   (remove, lobby and not s.get('pending') and roster.selection()),
                   (clear, lobby and not s.get('pending') and s.get('slots')),
                   (seats, resizable), (stop, not op.stop.is_set())]
        for widget, enable in allowed:
            widget.config(state='normal' if enable else 'disabled',
                          bg=colors['accent' if enable and widget in (add, start, resume)
                                    else 'border' if enable else 'card'],
                          fg=colors['bg' if enable and widget in (add, start, resume)
                                    else 'danger' if widget is stop else 'text'])
        combo.config(state='readonly' if active and not playing and not s.get('batch') else 'disabled')
        total.config(state='readonly' if lobby else 'disabled')
        detail = s.get('problem') or s.get('notice', '')
        if not started and phase not in ('failed', 'stopped'):
            detail = ('The first launch may show a blank game window for a few minutes. Keep both windows open.'
                      if waiting == 'Starting game' else
                      'Stay in the lobby until the seat count appears.' if waiting == 'Checking lobby' else
                      'Choose Play, then Local. Host a Classic lobby on The Skeld.')
        if lobby and not s.get('problem') and not s.get('batch') and ready and not ran:
            detail = 'Guests are connected. Press Start here, then start the round in the game.'
        if resizable and not s.get('problem') and not detail.startswith('Host confirmed'):
            detail = 'Choose how many AI to add. Room size is optional and can only be changed while alone and paused.'
        if active and s.get('pending') and not ready and not s.get('problem'):
            detail = ('Stay in the lobby. Allow about 4 seconds per guest for host confirmation.'
                      if s.get('lobby') else 'Waiting for host confirmation. Choose Play Again at the results.')
        deadline = getattr(op, 'session_end', None)
        if deadline and phase == 'stopped':
            detail = 'Guests stopped. Quit the game, then close this panel to finish cleanup.'
        if deadline and phase != 'failed' and deadline - monotonic() < 120:
            left = max(0, int(deadline + 120 - monotonic()))
            detail = f'Exit the private game soon. The session closes in {left//60}:{left%60:02d}.'
        notice.config(text=detail, fg=colors['danger' if s.get('problem') else 'text'])
        if started and active or deadline:
            remaining = max(0, int(deadline - monotonic() if deadline else op.seconds - (monotonic()-started)))
            clock.config(text=f'{remaining//60:02d}:{remaining%60:02d} left')
        else:
            clock.config(text='')
        root.after(260, refresh)

    refresh()
    try:
        root.mainloop()
    finally:
        op.submit('stop')
        if started:
            op.done.wait(30)
    return 0 if op.current.get('stage') == 'stopped' or not started and op.current.get('stage') != 'failed' else 1


def console(op):
    print('Private Classic | status | seats 10 or seats 15 | add N | remove EHRAI02 | remove all | start | pause | resume | language off | stop', flush=True)

    def prompt():
        while not op.stop.is_set():
            command = sys.stdin.readline(120)
            if not command or len(command) >= 120:
                op.submit('stop')
                return
            if not op.submit(command):
                print('Command already pending.', flush=True)
            if op.stop.is_set():
                return

    threading.Thread(target=prompt, daemon=True).start()
    started = monotonic()
    lobby_ready = _LobbyReady()
    while not lobby_ready.update(_lobby_sample(op.config.private_host_pid, op.config.run_id)):
        if op.stop.wait(.3):
            return _end_wait(op)
        if monotonic() - started > 600:
            return _end_wait(op, expired=True)
    if op.stop.is_set():
        return _end_wait(op)
    threading.Thread(target=op.work, name='local-controller').start()
    last = None
    try:
        while not op.done.wait(.25):
            status = op.current
            if status != last:
                print(json.dumps(status, separators=(',', ':')), flush=True)
                last = status
    finally:
        op.submit('stop')
        op.done.wait(30)
    print(json.dumps(op.current), flush=True)
    return 0 if op.current.get('stage') == 'stopped' else 1


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--classic', action='store_true', required=True)
    parser.add_argument('--build', type=Path, required=True)
    parser.add_argument('--pid', type=int, required=True)
    parser.add_argument('--run-id', required=True)
    parser.add_argument('--limit', type=int, choices=range(1, 15), default=14)
    parser.add_argument('--seconds', type=int, default=1800)
    parser.add_argument('--model', choices=('off', *MODELS), default='hybrid')
    parser.add_argument('--console', action='store_true')
    parser.add_argument('--records', type=Path)
    parser.add_argument('--confirm-private-local', action='store_true', required=True)
    args = parser.parse_args(argv)
    if not 20 <= args.seconds <= 21600:
        parser.error('Use a duration between 20 seconds and 6 hours')
    folder = args.records or (Path.home() / 'AppData/Local/EHR-AI/Sessions' / uuid4().hex)
    try:
        with ControllerOwner():
            op = Operator(args.build, args.pid, args.run_id, folder, args.model, args.seconds, args.limit)
            result = console(op) if args.console else interface(op)
            if result and op.current.get('problem'):
                print(op.current['problem'], file=sys.stderr, flush=True)
            return result
    except ControllerAlreadyRunning:
        print('Another EHR AI controller is open.', flush=True)
        return 2
