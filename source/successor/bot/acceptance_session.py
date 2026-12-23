"""Fixed-token projections for the existing session and guarded action transports.

No bridge reader, model call, file write, or gameplay action lives here.
"""
from __future__ import annotations

import time
import threading
from acceptance_recorder import Recorder, RecorderError


class TimingUnavailable(RuntimeError):
    """Fixed UI error for a missing install or unusable private destination."""


def _working_set_mib():
    """Current Windows process only. Omit unavailable samples."""
    import os
    if os.name != 'nt':
        return None
    import ctypes as c
    class Counters(c.Structure):
        _fields_ = [('size',c.c_uint32), ('faults',c.c_uint32),
                    ('peak',c.c_size_t), ('working_set',c.c_size_t),
                    ('other',c.c_size_t*6)]
    stats = Counters()
    stats.size = c.sizeof(stats)
    try:
        read = c.WinDLL('kernel32').K32GetProcessMemoryInfo
        read.argtypes = [c.c_void_p, c.POINTER(Counters), c.c_uint32]
        read.restype = c.c_int
        if read(c.c_void_p(-1), c.byref(stats), stats.size):
            return round(stats.working_set / (1024*1024))
    except (AttributeError, OSError):
        pass
    return None


class PanelTiming:
    """Optional one-session measurement. All filesystem work runs on the owner worker."""
    def __init__(self, folder):
        self.folder = folder
        self.events = None
        self.saved = False

    def _destination(self):
        import os
        from acceptance_manifest import _path, _no_links
        path = _path(self.folder)
        if str(path).startswith('\\\\') or path.is_relative_to(self.root):
            raise TimingUnavailable()
        if os.name == 'nt':
            import ctypes
            drive_type = ctypes.WinDLL('kernel32').GetDriveTypeW
            drive_type.argtypes = [ctypes.c_wchar_p]
            drive_type.restype = ctypes.c_uint
            if drive_type(path.anchor) != 3:
                raise TimingUnavailable()
        _no_links(path)
        if not path.is_dir() or any((p/'Among Us.exe').exists() for p in (path, *path.parents)):
            raise TimingUnavailable()
        info = path.stat()
        return path, info.st_dev, info.st_ino

    def prepare(self, config):
        from pathlib import Path
        from acceptance_manifest import panel_installation, panel_digest
        from session_startup import social_option_error
        try:
            if (self.events is not None or (config.use_qwen and not config.execute)
                    or social_option_error(execute=config.execute, use_model=config.use_qwen,
                                           chat=config.auto_chat, vote=config.auto_vote)):
                raise TimingUnavailable()
            self.root = Path(__file__).absolute().parents[1]
            self.destination = self._destination()
            self.identity = panel_installation(self.root)
            mode = 'model' if config.use_qwen else 'deterministic' if config.execute else 'preview'
            digest = panel_digest(*self.identity[:2], mode, config.auto_chat, config.auto_vote)
            self.events = SessionEvidence(Recorder(digest),
                condition='model_unknown' if config.use_qwen else 'deterministic')
            self._window = None
        except Exception:
            raise TimingUnavailable() from None

    def tick_started(self):
        self._start = time.monotonic()
        if self._window is None:
            self._window, self._cpu, self._maximum = self._start, time.process_time(), 0

    def tick_finished(self):
        """At most one set of process observations per second, on the worker."""
        import os
        now = time.monotonic()
        self._maximum = max(self._maximum, now - self._start)
        elapsed = now - self._window
        if elapsed < 1:
            return
        def sample(name, value):
            if value is not None:
                self.events.recorder.metric(self.events.case, name=name, condition=self.events.condition,
                                            value=value, source='fresh_local_observation')
        cpu = time.process_time()
        cores = os.cpu_count()
        if cores:
            sample('controller_cpu_percent', min(100,round(100*(cpu-self._cpu)/(elapsed*cores))))
        sample('controller_max_tick_ms', round(self._maximum*1000))
        sample('controller_working_set_mib', _working_set_mib())
        self._window = None

    def paused(self):
        # Do not divide active CPU time by an arbitrarily long pause.
        self._window = None

    def finish(self, managed):
        import uuid
        from acceptance_manifest import panel_installation
        from live_acceptance import outstanding
        # A worker may lose the bridge after the last tick, just before Stop.
        if (getattr(getattr(managed, 'bridge', None), 'runtime_failure', None)
                or self.events.failed or self.events._phase is None or outstanding(managed.session)
                or not self.events.recorder.summary(required_cases=['FM-1'])['complete']
                or managed.session.events is not self.events
                or panel_installation(self.root) != self.identity
                or self._destination() != self.destination):
            return
        output = self.destination[0]/('ehr-timing-'+uuid.uuid4().hex+'.json')
        # No human outcome is inferred. FM-1 remains NOT-RUN even with valid samples.
        summary = self.events.recorder.export(output, required_cases=['FM-1'])
        self.saved = summary['complete']


class SessionEvidence:
    def __init__(self, recorder: Recorder, *, case='FM-1', condition='model_unknown', clock=time.monotonic):
        self.recorder, self.case, self.condition, self.clock = recorder, case, condition, clock
        self.round_index = 0
        self.failed = False
        self._phase = None
        self._selection = None
        self._actions = set()
        self._lock = threading.RLock()

    def _safe(self, call):
        try:
            with self._lock:
                return call()
        except Exception:
            self.failed = True
            self.recorder.invalidate()
            return None

    def event(self, kind, **fields):
        """Only explicitly projected primitive fields; never a whole state/result."""
        def record():
            if kind == 'phase':
                self.round_index = fields['round_index']
                identity = (fields['phase'], self.round_index, fields['perception'])
                if identity != self._phase:
                    self.recorder.observation(self.case, condition=self.condition, **fields)
                    self._phase = identity
            elif kind == 'selection':
                identity=(fields['goal'],tuple(fields['available']),fields['reason'])
                if identity != self._selection:
                    self.recorder.selection(self.case, **fields)
                    self._selection=identity
            elif kind == 'worker':
                self.recorder.worker(self.case, **fields)
            elif kind == 'proposal':
                self.recorder.proposal(self.case, **fields)
            elif kind == 'cancel':
                for number in tuple(self._actions):
                    self.recorder.cancel(number)
                self._actions.clear()
            else:
                raise RecorderError('invalid-projection')
        self._safe(record)

    def factory(self, kind):
        with self._lock:
            round_index = self.round_index
        return lambda: ActionEvidence(self, kind, round_index)

    def action(self, kind):
        """Capture a recorder-local round ordinal at skill creation, no game IDs."""
        return ActionEvidence(self, kind, self.round_index)


class ActionEvidence:
    def __init__(self, owner, kind, round_index):
        self.owner, self.kind, self.round_index = owner, kind, round_index
        self.number = None

    def __call__(self, stage, status=None):
        def record():
            if stage == 'dispatch':
                if self.number is not None:
                    raise RecorderError('duplicate-dispatch')
                self.number = self.owner.recorder.dispatch(self.owner.case, action=self.kind, round_index=self.round_index)
                self.owner._actions.add(self.number)
            elif stage == 'ack' and self.number is not None:
                self.owner.recorder.acknowledgement(self.number, status=status)
            else:
                raise RecorderError('invalid-action-projection')
        self.owner._safe(record)


def emit(observer, stage, status=None):
    """Instrumentation failure cannot prevent native cancellation/cleanup."""
    if observer is None:
        return
    try:
        observer(stage, status)
    except Exception:
        # Production observer records its own incompleteness. No exception text.
        pass


def invalidate(events):
    try:events.recorder.invalidate()
    except Exception:pass


def safe_factory(events, kind):
    """Both factory construction and individual allocation are observational."""
    if events is None:return None
    try:factory=events.factory(kind)
    except Exception:
        invalidate(events)
        return None
    def create():
        try:return factory()
        except Exception:
            invalidate(events)
            return None
    return create


def observer_from(factory):
    if factory is None:return None
    try:return factory()
    except Exception:
        # Production safe_factory already makes incompleteness sticky.
        # Arbitrary injected callbacks still cannot prevent cleanup.
        return None
