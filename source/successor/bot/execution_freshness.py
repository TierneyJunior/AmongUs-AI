"""Fail-closed snapshot refresh for explicit vote/role execution.

The controller and bridge use loopback on the same machine, hence the same
wall clock. Sequence progression rejects repeated cache reads; the timestamp
also rejects a cache that froze just after the original decision snapshot.
"""
from __future__ import annotations

import time
from typing import Callable

from bridge_compatibility import require_bridge

MAX_STATE_AGE_SECONDS = 2.0
REFRESH_WAIT_SECONDS = 1.0


def _metadata(state: dict) -> tuple[str, int, int]:
    bridge = state.get("bridge") or {}
    session = bridge.get("stateSession")
    sequence = bridge.get("stateSequence")
    observed = bridge.get("stateObservedAtUnixMs")
    if (not isinstance(session, str) or not session.strip()
            or type(sequence) is not int or sequence <= 0
            or type(observed) is not int or observed <= 0):
        raise RuntimeError("freshness telemetry unavailable; rebuild and relaunch the bridge")
    return session, sequence, observed


def read_fresh_state(original: dict, reader: Callable[[], dict]) -> dict:
    """Wait briefly for a newer tick, never retry actions or a failed read."""
    require_bridge(original, "guarded_freshness")
    session, sequence, _ = _metadata(original)
    deadline = time.monotonic() + REFRESH_WAIT_SECONDS
    while True:
        current = reader()
        if not isinstance(current, dict) or current.get("ready") is not True:
            raise RuntimeError("bridge state is not ready")
        require_bridge(current, "guarded_freshness")
        new_session, new_sequence, observed = _metadata(current)
        if new_session != session or new_sequence < sequence:
            raise RuntimeError("bridge session changed; discard the proposal")
        age = time.time() - observed / 1000.0
        if age < -0.5 or age > MAX_STATE_AGE_SECONDS:
            raise RuntimeError("bridge state is stale or its clock changed")
        if new_sequence > sequence:
            return current
        if time.monotonic() >= deadline:
            raise RuntimeError("bridge state did not advance; action not sent")
        time.sleep(0.05)
