"""Passive, content-free observations of existing shared prompt serialization.

No serialization, I/O, clocks, counters, model calls or authority live here.
The three fixed slots describe byte preparation only, not model admission or
success. A refusal's byte count is a measured prefix lower bound, never a total.
"""
from contextlib import contextmanager
from contextvars import ContextVar
from dataclasses import dataclass
import threading


_RECORDER = ContextVar('prompt_budget_recorder', default=None)
_STAGE = ContextVar('prompt_budget_stage', default=None)
_STAGES = ('original', 'candidate', 'request')


@dataclass(frozen=True)
class BudgetObservation:
    stage: str
    status: str
    budget_bytes: int
    observed_bytes: int
    measurement: str


class BudgetRecorder:
    """One proposal's bounded observations; never stores a prompt or exception."""
    def __init__(self):
        self._lock = threading.Lock()
        self._observations = {}
        self._preflight_pending = False
        self._disabled = False

    def disable(self):
        with self._lock:
            self._disabled = True
            self._observations.clear()

    def begin(self, stage):
        if type(stage) is not str or stage not in _STAGES:
            return
        with self._lock:
            if stage == 'original':
                self._observations.clear()
                self._preflight_pending = True
            elif stage == 'candidate':
                self._observations.pop('candidate', None)
                self._observations.pop('request', None)
            elif stage == 'request':
                if not self._preflight_pending:
                    self._observations.clear()
                self._observations.pop('request', None)
                self._preflight_pending = False

    def record(self, stage, budget, count, *, exceeded):
        # Only exact allowlisted scalar metadata can enter a retained snapshot.
        if (type(stage) is not str or stage not in _STAGES
                or type(budget) is not int or budget < 1
                or type(count) is not int or count < 1
                or type(exceeded) is not bool
                or (count > budget) != exceeded):
            return
        observation = BudgetObservation(stage,
            'budget-exceeded' if exceeded else 'within-budget', budget, count,
            'lower-bound' if exceeded else 'exact')
        with self._lock:
            if not self._disabled:
                self._observations[stage] = observation

    def snapshot(self):
        with self._lock:
            if self._disabled:
                return ()
            return tuple(self._observations[key] for key in _STAGES
                         if key in self._observations)


def _disable(recorder=None):
    # A context-plumbing failure makes observations unavailable, never guessed.
    try:
        current = _RECORDER.get()
        for value in (recorder, current):
            if type(value) is BudgetRecorder:
                value.disable()
    except Exception:
        pass


@contextmanager
def bind(recorder):
    token = stage_token = None
    try:
        token = _RECORDER.set(recorder)
        stage_token = _STAGE.set(None)
    except Exception:
        _disable(recorder)
    try:
        yield
    finally:
        for variable, saved in ((_STAGE, stage_token), (_RECORDER, token)):
            if saved is not None:
                try:
                    variable.reset(saved)
                except Exception:
                    _disable(recorder)


@contextmanager
def stage(name):
    token = None
    try:
        name = name if type(name) is str and name in _STAGES else None
        recorder = _RECORDER.get()
        if type(recorder) is BudgetRecorder:
            recorder.begin(name)
        token = _STAGE.set(name)
    except Exception:
        _disable()
    try:
        yield
    finally:
        if token is not None:
            try:
                _STAGE.reset(token)
            except Exception:
                _disable()


def record(budget, count, *, exceeded):
    """Best effort only, outside runtime/adapter locks; no text is retained."""
    try:
        recorder = _RECORDER.get()
        if type(recorder) is BudgetRecorder:
            recorder.record(_STAGE.get(), budget, count, exceeded=exceeded)
    except Exception:
        # Optional diagnostics must not turn a refusal into success or vice versa.
        pass
