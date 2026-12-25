"""Numeric controls, counts and short local model labels. No player text or model output."""
import ctypes as C
from ctypes import wintypes as W
import struct
import threading
from time import monotonic
from uuid import UUID

from private_panel import _end_wait, _lobby_sample, _LobbyReady
from private_models import BUILTIN, MIXED, LFM_NAMES, INSTRUCT, badge, origin

STAGES = ('waiting', 'connecting', 'paused', 'running', 'stopping', 'stopped', 'failed')
MODELS = ('off', 'qwen3:0.6b', 'qwen3:4b', 'hybrid', BUILTIN)
PACES = ('calm', 'social', 'lively')
REQUEST = struct.Struct('<qqqqii')
STATUS = struct.Struct('<qqqq22i24s24s')
RECAP = struct.Struct('<10i')
LANE_SIZE = 64 + STATUS.size + RECAP.size


def selection(op, number, value, room, issued_in):
    state = op.current
    if number == 8 and value == 0:
        return 'stop'
    if state['stage'] not in ('running', 'paused') or op.stop.is_set():
        return None
    if number == 2 and value == 0:
        return 'pause'
    if op.executing.is_set() or not op.commands.empty() or op.interrupt.is_set():
        return None
    if number == 3 and value == 0 and state['stage'] == 'paused':
        return 'resume'
    if number == 7 and 0 <= value < len(PACES):
        return 'pace ' + PACES[value]
    if not room or not state.get('lobby') or room[3] != issued_in:
        return None
    if number == 1 and 1 <= value <= min(14, room[1] - room[0], state.get('free', 0)):
        return f'add-run {value}'
    if number == 4 and 1 <= value <= 14:
        label = f'EHRAI{value:02d}'
        if any(x['label'] == label and not x['closed'] for x in state['slots'].values()):
            return 'remove ' + label
    if number == 5 and value == 0 and state.get('active'):
        return 'remove all'
    if state['stage'] == 'paused':
        if number == 6 and room[0] == 1 and (room[1], value) in ((10, 15), (15, 10)):
            return f'seats {value}'
        if (number == 9 and 0 <= value < len(MODELS) and
                state.get('controls', {}).get('brain_mask', 15) & (1 << value)):
            return 'language ' + MODELS[value]
        controls = state.get('controls', {})
        if (state.get('batch') or state.get('pending') or not controls.get('options') or
                state.get('model', {}).get('model') not in MODELS[1:]):
            return None
        if number in (10, 11) and 0 <= value < len(controls.get('options', ())):
            key = 'lobby_voice' if number == 10 else 'meeting_voice'
            return f'voice {key} {value}'
        if number == 12 and value == 0 and controls.get('can_save'):
            return 'remember'
    return None


def fields(state, room, busy, seconds, rejected):
    mask = 0
    for actor in state.get('slots', {}).values():
        name = actor['label']
        if (not actor['closed'] and len(name) == 7 and name.startswith('EHRAI')
                and name[-2:].isdigit() and 1 <= int(name[-2:]) <= 14):
            mask |= 1 << (int(name[-2:]) - 1)
    model = state.get('model', {}).get('model')
    lobby = bool(room and state.get('lobby'))
    started = state.get('return_since')
    # Advisory only. The transports enforce their own original time limits.
    reason = state.get('stop_reason')
    remaining = (-4 if reason in ('deadline', 'time-limit') else
                 -3 if reason == 'resource-limit' else -2 if reason == 'return-timeout' else
                 -1 if started is None or room else max(0, min(100, int(100 - (monotonic() - started)))))
    choices = state.get('controls', {})
    options = choices.get('options', ())
    left, right = (choices.get(key, '') for key in ('lobby_voice', 'meeting_voice'))
    def extra(tag):
        return bool(tag and tag not in (MIXED, INSTRUCT) and origin(tag) == 'other')
    flags = (int(bool(choices.get('saved'))) | int(bool(choices.get('stale'))) << 1 |
             int(any(tag in options for tag in LFM_NAMES)) << 2 | int(extra(left)) << 3 |
             int(extra(right)) << 4 | int(bool(choices.get('can_save'))) << 5)
    return (3, STAGES.index(state['stage']), int(lobby), state.get('active', 0), state.get('pending', 0),
            room[1] if lobby else 0, room[0] if lobby else 0,
            max(0, min(room[1] - room[0], state.get('free', 0))) if lobby else 0,
            state.get('batch', 0), int(busy), MODELS.index(model) if model in MODELS else 0,
            PACES.index(state.get('pace', 'lively')), max(0, int(seconds)), int(rejected),
            int(bool(state.get('problem'))), mask, remaining,
            choices.get('brain_mask', 1), len(options), flags,
            options.index(left) if left in options else -1, options.index(right) if right in options else -1,
            badge(left).encode('ascii'), badge(right).encode('ascii'))


def recap(state, room):
    values = state.get('debrief', ())
    if (room and state.get('lobby') and isinstance(values, tuple) and len(values) == 10 and
            all(type(n) is int and 0 <= n < 1000000 for n in values) and
            values[0] > 0 and 1 <= values[1] <= 14 and values[6] <= min(values[1], values[3]) and
            values[7] <= values[4] and values[9] <= values[8]):
        return RECAP.pack(*values)
    return bytes(RECAP.size)


class LocalControls:
    """Only the private helper may create this mapping. Each side owns one aligned lane."""
    def __init__(self, pid, run):
        self.name = fr'Local\EhrAiControls3-{pid}-{UUID(run).hex}'
        self.handle = self.ptr = None
        self.ack = self.sequence = 0
        self.rejected = False
        self.k = k = C.WinDLL('kernel32', use_last_error=True)
        k.OpenFileMappingW.argtypes = [W.DWORD, W.BOOL, W.LPCWSTR]
        k.OpenFileMappingW.restype = W.HANDLE
        k.MapViewOfFile.argtypes = [W.HANDLE, W.DWORD, W.DWORD, W.DWORD, C.c_size_t]
        k.MapViewOfFile.restype = C.c_void_p
        k.UnmapViewOfFile.argtypes = [C.c_void_p]
        k.CloseHandle.argtypes = [W.HANDLE]
        k.GetTickCount64.restype = C.c_int64

    def opened(self):
        if self.ptr:
            return True
        self.handle = self.k.OpenFileMappingW(6, False, self.name)
        if self.handle:
            self.ptr = self.k.MapViewOfFile(self.handle, 6, 0, 0, LANE_SIZE)
            if not self.ptr:
                self.close()
        return bool(self.ptr)

    def close(self):
        if self.ptr:
            self.k.UnmapViewOfFile(self.ptr)
        if self.handle:
            self.k.CloseHandle(self.handle)
        self.handle = self.ptr = None

    def tick(self, op, room, seconds):
        if not self.opened():
            return False
        now = self.k.GetTickCount64()
        ptr = self.ptr
        # Windows x64, aligned single-writer stamps. Read before *and* after the body.
        stamp = C.c_int64.from_address(ptr)
        first = stamp.value
        if first > self.ack and not first & 1:
            seq, at, session, version, number, value = REQUEST.unpack(C.string_at(ptr, REQUEST.size))
            if first == seq == stamp.value:
                self.ack = seq
                command = selection(op, number, value, room, session) if (
                    version == 3 and 0 <= now - at <= 900) else None
                self.rejected = not (command and op.submit(command))
        busy = op.executing.is_set() or not op.commands.empty() or op.interrupt.is_set()
        state = op.current
        data = fields(state, room, busy, seconds, self.rejected)
        self.sequence += 2
        payload = STATUS.pack(self.sequence, now, self.ack, room[3] if room else 0, *data)
        stamp = C.c_int64.from_address(ptr + 64)
        stamp.value = self.sequence - 1
        C.memmove(ptr + 72, payload[8:], len(payload) - 8)
        C.memmove(ptr + 232, recap(state, room), RECAP.size)
        stamp.value = self.sequence
        return True


def in_game(op, *, startup_seconds=600, expected_room=None):
    """Preserve the same fresh lobby and lifetime checks as the desktop panel."""
    pid, run = op.config.private_host_pid, op.config.run_id
    channel = LocalControls(pid, run)
    start = monotonic()
    ready = _LobbyReady()
    began = False
    try:
        while not op.done.is_set():
            now = monotonic()
            room = _lobby_sample(pid, run)
            connected = channel.tick(op, room, op.session_end - now)
            if not began:
                if expected_room is not None and (room and room[3] != expected_room or now - start > startup_seconds):
                    _end_wait(op, expired=True)
                    return 16
                if op.stop.is_set() or now - start > startup_seconds:
                    _end_wait(op, expired=not op.stop.is_set())
                    break
                if room and not connected and now - start > min(15, startup_seconds):
                    raise RuntimeError('The private controls did not load. Reopen the helmet in a Local Classic lobby.')
                if connected and ready.update(room):
                    threading.Thread(target=op.work, name='local-controller').start()
                    began = True
            op.done.wait(.08)
    finally:
        op.submit('stop')
        if began:
            op.done.wait(30)
        try:
            channel.tick(op, None, 0)
        finally:
            channel.close()
    return 0 if op.current.get('stage') == 'stopped' else 1
