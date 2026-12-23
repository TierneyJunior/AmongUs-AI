"""Lifetime of a single Windows Local host. All handles belong to this launch."""
from __future__ import annotations

import _winapi
import ctypes as C
from ctypes import wintypes as W
import json
import os
from pathlib import Path
import shutil
import subprocess
from time import monotonic
import threading

from safe_copy import GAME, NAME, PLUGIN, ROOT, digest, plain, require, save, utc

KERNEL = C.WinDLL('kernel32', use_last_error=True)
H = W.HANDLE
SIZE = C.c_size_t
PTR = C.c_void_p


def native(name, result, *args):
    call = getattr(KERNEL, name)
    call.argtypes = list(args)
    call.restype = result
    return call


class BasicLimits(C.Structure):
    _fields_ = [('process_time', C.c_int64), ('job_time', C.c_int64), ('flags', W.DWORD),
                ('min_ws', SIZE), ('max_ws', SIZE), ('processes', W.DWORD), ('affinity', SIZE),
                ('priority', W.DWORD), ('scheduling', W.DWORD)]


class Limits(C.Structure):
    _fields_ = [('basic', BasicLimits), ('io', C.c_uint64 * 6), ('per_process', SIZE),
                ('per_job', SIZE), ('peak_process', SIZE), ('peak_job', SIZE)]


class Memory(C.Structure):
    _fields_ = [('length', W.DWORD), ('load', W.DWORD), ('total', C.c_uint64), ('free', C.c_uint64),
                ('total_commit', C.c_uint64), ('reserve', C.c_uint64), ('page', C.c_uint64),
                ('free_page', C.c_uint64), ('extended', C.c_uint64)]


job_new = native('CreateJobObjectW', H, PTR, W.LPCWSTR)
job_set = native('SetInformationJobObject', W.BOOL, H, C.c_int, PTR, W.DWORD)
job_query = native('QueryInformationJobObject', W.BOOL, H, C.c_int, PTR, W.DWORD, PTR)
job_assign = native('AssignProcessToJobObject', W.BOOL, H, H)
resume = native('ResumeThread', W.DWORD, H)
image = native('QueryFullProcessImageNameW', W.BOOL, H, W.DWORD, W.LPWSTR, C.POINTER(W.DWORD))
times = native('GetProcessTimes', W.BOOL, H, PTR, PTR, PTR, PTR)
memory_status = native('GlobalMemoryStatusEx', W.BOOL, PTR)


def ok(value):
    if not value:
        raise C.WinError(C.get_last_error())
    return value


def memory():
    status = Memory(length=C.sizeof(Memory))
    ok(memory_status(C.byref(status)))
    return status.free, status.reserve


def idle(recovery=False):
    # Read existing process and endpoint state. Never start or close another game or service.
    system = Path(os.environ['SystemRoot']) / 'System32/WindowsPowerShell/v1.0/powershell.exe'
    script = """
$ErrorActionPreference = 'Stop'
$net = [Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties()
[ordered]@{
  games = @(Get-Process -Name 'Among Us' -ErrorAction SilentlyContinue).Count
  steam = @(Get-Process -Name 'Steam' -ErrorAction SilentlyContinue).Count
  runtime = @(Get-Process -Name 'HeadlessRuntimeHost' -ErrorAction SilentlyContinue).Count
  udp = @($net.GetActiveUdpListeners() | Where-Object {$_.Port -eq 22023}).Count
  tcp = @($net.GetActiveTcpListeners() | Where-Object {$_.Port -ge 47777 -and $_.Port -le 47788}).Count
} | ConvertTo-Json -Compress
"""
    data = json.loads(subprocess.check_output([str(system), '-NoProfile', '-NonInteractive', '-Command', script],
                                              timeout=15, creationflags=subprocess.CREATE_NO_WINDOW))
    require(data['games'] == 0, 'Close Among Us before continuing.')
    if recovery:
        return data
    require(data['steam'] == 0, 'Close Steam for this private Local session.')
    require(not any(data[k] for k in ('runtime', 'tcp', 'udp')), 'The Local game port or another controller is active.')
    return data


def preflight(*, trial=False):
    check = idle()
    free, reserve = memory()
    floor = (7 if trial else 4) << 30
    require(min(free, reserve) >= floor, f'Leave at least {floor >> 30} GiB of free memory for this session.')
    disk = shutil.disk_usage(ROOT if ROOT.exists() else Path(os.environ['LOCALAPPDATA'])).free
    require(disk >= 3 << 30, 'Leave at least 3 GiB free on the local game drive.')
    return dict(check, freeBytes=free, reserveBytes=reserve, availableDisk=disk, utc=utc())


def native_identity(handle):
    size = W.DWORD(32768)
    path = C.create_unicode_buffer(size.value)
    ok(image(handle, 0, path, C.byref(size)))
    require(Path(path.value) == GAME / NAME, 'The game process did not match the private copy.')
    stamps = [C.c_uint64() for _ in range(4)]
    ok(times(handle, *(C.byref(s) for s in stamps)))
    return stamps[0].value


class Host:
    def __init__(self, session, run, seconds, *, trial=False):
        self.folder, self.run, self.seconds = session, run, seconds
        self.trial = trial
        self.job = self.process = None
        self.pid = self.peak = 0
        self.exited = threading.Event()
        self.limit = threading.Event()
        self.halt = threading.Event()
        self.forced = False
        self.exit_code = None
        self.cause = 'not-started'
        self.thread = None
        self.error = None
        self.minimum_free = self.minimum_commit = 1 << 60
        self.before = monotonic()
        self.soft = self.hard = self.before

    def launch(self, expected, *, ingame=False):
        require(30 <= self.seconds <= 7200, 'Session limit outside supported range.')
        check = preflight(trial=self.trial)
        exe = plain(GAME / NAME, file=True)
        require(digest(GAME / PLUGIN) == expected, 'The staged helper has changed.')
        require(digest(exe) == self.game_hash(), 'The private game changed before launch.')
        tmp = self.folder / 'tmp'
        tmp.mkdir()
        env = {name: os.environ[name] for name in ('SystemRoot', 'WINDIR', 'USERPROFILE', 'APPDATA',
               'LOCALAPPDATA', 'HOMEDRIVE', 'HOMEPATH', 'ProgramData') if name in os.environ}
        env.update(PATH=os.environ['SystemRoot'] + '\\System32', TEMP=str(tmp), TMP=str(tmp),
                   EHRAI_PRIVATE_RUN=self.run)
        if ingame:
            env['EHRAI_LOCAL_CONTROLS'] = '1'
        self.job = ok(job_new(None, None))
        cap = Limits()
        # Kill on job close, private/job memory caps, at most the one owned host process.
        cap.basic.flags = 0x2000 | 0x100 | 0x200 | 0x8
        cap.basic.processes = 1
        cap.per_process = cap.per_job = (3 if self.trial else 4) << 30
        ok(job_set(self.job, 9, C.byref(cap), C.sizeof(cap)))
        dimensions = ('1086', '768') if self.trial else ('1152', '720')
        args = [str(exe), '-screen-fullscreen', '0', '-screen-width', dimensions[0], '-screen-height', dimensions[1]]
        self.before = monotonic()
        self.soft = self.before + self.seconds
        self.hard = self.soft + 120
        self.process, thread, self.pid, _ = _winapi.CreateProcess(
            str(exe), subprocess.list2cmdline(args), None, None, False, 0x4 | 0x400, env, str(GAME),
            subprocess.STARTUPINFO())
        try:
            ok(job_assign(self.job, self.process))
            creation = native_identity(self.process)
            save(self.folder / 'active.json', dict(pid=self.pid, run_id=self.run, utc=utc(), startedTick=self.before,
                soft=self.soft, deadline=self.hard, creation_filetime=creation, guard=check, capBytes=cap.per_process))
            require(resume(thread) == 1, 'The private game could not start.')
        finally:
            _winapi.CloseHandle(thread)
        self.cause = 'active'
        self.thread = threading.Thread(target=self._watch, name='private-lifetime', daemon=True)
        self.thread.start()

    @staticmethod
    def game_hash():
        from safe_copy import profile
        return profile()['required'][NAME]

    def _watch(self):
        try:
            low, next_sample = 0, 0
            while not self.halt.is_set():
                state = _winapi.WaitForSingleObject(self.process, 240)
                if state == 0:
                    self.exit_code = _winapi.GetExitCodeProcess(self.process)
                    if self.cause == 'active':
                        self.cause = 'game-exit'
                    return
                require(state == 258, 'Game status unavailable.')
                now = monotonic()
                if now >= self.hard:
                    self.cause = 'hard-limit'
                    self.forced = True
                    _winapi.TerminateProcess(self.process, 1460)
                    require(_winapi.WaitForSingleObject(self.process, 8000) == 0, 'The game did not stop.')
                    self.exit_code = _winapi.GetExitCodeProcess(self.process)
                    return
                if now >= self.soft and not self.limit.is_set():
                    self.cause = 'time-limit'
                    self.limit.set()
                if now >= next_sample:
                    snapshot = Limits()
                    ok(job_query(self.job, 9, C.byref(snapshot), C.sizeof(snapshot), None))
                    self.peak = max(self.peak, snapshot.peak_job)
                    free, commit = memory()
                    self.minimum_free = min(self.minimum_free, free)
                    self.minimum_commit = min(self.minimum_commit, commit)
                    reserve = min(free, commit)
                    low = low + 1 if reserve < (850 << 20) else 0
                    if low >= 3 or shutil.disk_usage(ROOT).free < 768 << 20:
                        self.cause = 'resource-limit'
                        self.limit.set()
                        self.hard = min(self.hard, now + 45)
                    next_sample = now + 2
        except BaseException as exc:
            self.error = exc
            self.cause = 'lifetime-error'
        finally:
            self.exited.set()

    def close(self):
        self.halt.set()
        if self.thread:
            self.thread.join(10)
            require(not self.thread.is_alive(), 'Game monitor is still running.')
        if self.process and _winapi.WaitForSingleObject(self.process, 0) != 0:
            # The kernel handle was returned by this launch. Never search by process name to terminate.
            self.forced = True
            _winapi.TerminateProcess(self.process, 1)
            require(_winapi.WaitForSingleObject(self.process, 10000) == 0, 'Check the private copy before recovery.')
        if self.job:
            _winapi.CloseHandle(self.job)
            self.job = None
        if self.process:
            self.exit_code = _winapi.GetExitCodeProcess(self.process)
            _winapi.CloseHandle(self.process)
            self.process = None
        return dict(pid=self.pid, utc=utc(), run_id=self.run, seconds=round(monotonic()-self.before, 2),
                    exit=self.exit_code, forced=self.forced, peakBytes=self.peak,
                    reserveMinimum=min(self.minimum_free, self.minimum_commit) if self.peak else None,
                    freeMinimum=self.minimum_free if self.peak else None,
                    commitMinimum=self.minimum_commit if self.peak else None, cause=self.cause)
