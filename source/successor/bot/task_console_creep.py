from __future__ import annotations

import json
import math
import time
from collections.abc import Callable

from task_runtime import check_cancelled

CREEP_TICK = 0.055
CREEP_TIMEOUT = 2.4
CREEP_STUCK_TIMEOUT = 0.70
CREEP_PROGRESS_EPSILON = 0.010
CREEP_MIN_GEOMETRIC_DISTANCE = 0.16

# Stand-off heuristics are positioning hints only, never permission to Use.
CREEP_SAFE_USE_DISTANCE = 0.55
CREEP_MATCH_ACCEPT_DISTANCE = 0.75
CREEP_SHIELD_TARGETED_USE_DISTANCE = 1.25
NATIVE_TARGET_TOLERANCE = 0.05


def _finite_number(value):
    return type(value) in (int, float) and math.isfinite(value)


def matches_native_task_use(interaction, target, expected_task_index,
                            expected_task_instance_id=None):
    """Only the current HUD Console's native readiness is admission evidence.

    Legacy taskMatch, names, types, nearest-console enrichment and matched index
    lists describe candidates, not the actual current normal Use consumer.
    """
    if not isinstance(interaction, dict) or not isinstance(target, dict):
        return False
    native = interaction.get('nativeTaskUse')
    if (not isinstance(native, dict) or native.get('available') is not True
            or type(expected_task_index) is not int or expected_task_index < 0
            or type(expected_task_instance_id) is not int
            or type(native.get('taskIndex')) is not int
            or type(native.get('taskInstanceId')) is not int
            or native['taskIndex'] != expected_task_index
            or native['taskInstanceId'] != expected_task_instance_id):
        return False
    values = (native.get('x'), native.get('y'), target.get('x'), target.get('y'))
    return (all(_finite_number(v) for v in values)
            and math.hypot(values[0]-values[2], values[1]-values[3]) <= NATIVE_TARGET_TOLERANCE)


def match_accept_distance(target: dict) -> float:
    """Legacy stand-off hint, not a readiness predicate."""
    types = {str(value).casefold() for value in target.get('taskTypes') or []}
    return CREEP_SHIELD_TARGETED_USE_DISTANCE if 'primeshields' in types else CREEP_MATCH_ACCEPT_DISTANCE


def creep_until_task_usable(
    navigator,
    target: dict,
    read_task_state: Callable[[], tuple[dict, dict, dict]],
    *,
    expected_task_index: int | None = None,
    expected_task_instance_id: int | None = None,
    deadline: float | None = None,
) -> tuple[bool, float, str]:
    """Bounded movement toward a console; proximity alone never reports usable."""
    if not all(_finite_number(target.get(k)) for k in ('x', 'y')):
        raise RuntimeError('Task console coordinates unavailable.')
    tx, ty = target['x'], target['y']
    started = time.monotonic()
    expires = min(started + CREEP_TIMEOUT, deadline) if deadline is not None else started + CREEP_TIMEOUT
    last_progress = started
    best_distance = float('inf')
    last_distance = float('inf')
    static_route = getattr(navigator, '_fair_static_navigation', False) is True
    route_identity = None
    previous_state = None
    try:
        while True:
            check_cancelled()
            if time.monotonic() >= expires:
                return False, last_distance, 'final approach timed out; native HUD readiness remains unverified'
            if static_route and previous_state is not None:
                from fair_navigation import _read_motion
                latest = []
                def refresh():
                    sample = read_task_state()
                    latest[:] = [sample]
                    return sample[0]
                state = _read_motion(navigator, previous_state, route_identity, refresh,
                                     'during final task approach')
                interaction = latest[0][2]
            else:
                state, _, interaction = read_task_state()
                if static_route:
                    from fair_navigation import _admit
                    route_identity = _admit(navigator, state)
            if static_route:
                previous_state = state
            check_cancelled()
            self_state = state.get('self') or {}
            if not all(_finite_number(self_state.get(k)) for k in ('x', 'y')):
                raise RuntimeError('Player position unavailable during task approach.')
            x, y = self_state['x'], self_state['y']
            dx, dy = tx-x, ty-y
            distance = last_distance = math.hypot(dx, dy)
            if time.monotonic() >= expires:
                return False, distance, 'final approach timed out; native HUD readiness remains unverified'
            if matches_native_task_use(interaction, target, expected_task_index, expected_task_instance_id):
                return True, distance, 'exact task is the native-ready HUD target'
            now = time.monotonic()
            if distance < best_distance - CREEP_PROGRESS_EPSILON:
                best_distance, last_progress = distance, now
            if distance <= CREEP_MIN_GEOMETRIC_DISTANCE:
                return False, distance, 'reached console transform without exact native-ready HUD target'
            if now-last_progress >= CREEP_STUCK_TIMEOUT:
                return False, distance, 'live collider stopped approach; native HUD readiness remains unverified'
            if now >= expires:
                return False, distance, 'final approach timed out; native HUD readiness remains unverified'
            check_cancelled()
            if time.monotonic() >= expires:
                return False, distance, 'final approach timed out; native HUD readiness remains unverified'
            magnitude = max(distance, 1e-6)
            command = {'action':'move', 'x':dx/magnitude, 'y':dy/magnitude}
            if static_route:
                from fair_navigation import LEASE_MS
                command['leaseMs'] = LEASE_MS
            ack = navigator.send_line(json.dumps(command))
            if static_route and (not isinstance(ack, dict) or ack.get('ok') is not True
                    or ack.get('parsedAction') != 'move' or ack.get('queued') is not True
                    or type(ack.get('leaseMs')) is not int or ack['leaseMs'] != LEASE_MS):
                raise RuntimeError('final approach movement acknowledgement unverified; no retry')
            time.sleep(min(CREEP_TICK, max(0., expires-time.monotonic())))
    finally:
        navigator.stop()
