from __future__ import annotations

import math
import fair_view
from bridge_compatibility import FEATURE_RELEASES, SOURCE_BRIDGE_VERSION

BODY_TELEMETRY_VERSION = 1
DEFAULT_REPORT_ACTION_PORT = 47783
MAX_BODY_ROWS = 255


def legacy_report_profile(state: dict) -> bool:
    """The focused wire has no report action, even with a verified body view."""
    bridge = state.get('bridge') if type(state) is dict else None
    role = state.get('role') if type(state) is dict else None
    if type(bridge) is not dict or 'protocol' in bridge or type(role) is not dict:
        return False
    version = bridge.get('version')
    if (type(version) is not str or version not in FEATURE_RELEASES['guarded_freshness']
            or role.get('adapterStatus') == 'focused-own-visible-panel'
            or role.get('compatibilityStatus') == 'focused-plain-crew'):
        return False
    if version == SOURCE_BRIDGE_VERSION:
        # Historical HUD fixtures share the version number. Require their
        # full gameplay layers so a dropped protocol cannot enable a report.
        from session_state import coherent, phase
        guard = bridge.get('reportActionGuardVersion')
        try:
            return (type(guard) is int and guard == 2
                    and phase(state) == 'gameplay' and coherent(state))
        except (AttributeError, KeyError, TypeError, ValueError, RuntimeError):
            return False
    return True


def body_telemetry_available(state: dict) -> bool:
    bridge = state.get("bridge") or {}
    version = bridge.get("bodyTelemetryVersion") if isinstance(bridge, dict) else None
    return type(version) is int and version >= BODY_TELEMETRY_VERSION


def body_view_available(state: dict) -> bool:
    """Require a same-snapshot verified fair view, not merely a schema version."""
    if not body_telemetry_available(state) or not fair_view.channel_available(state, 'bodies', MAX_BODY_ROWS):
        return False
    # Never select one of two contradictory visible identities. A hidden
    # row must not affect either the decision or the observation stamp.
    parents, instances = set(), set()
    for row in state['perception']['bodies']:
        if not isinstance(row, dict) or row.get('lineOfSight') is not True:
            continue
        for key, seen in (('parentId', parents), ('instanceId', instances)):
            value = row.get(key)
            if type(value) is int:
                if value in seen:
                    return False
                seen.add(value)
    return True


def _valid_number(value):
    try:
        return type(value) in (int, float) and math.isfinite(value)
    except OverflowError:
        return False


def bodies(state: dict) -> list[dict]:
    """Project only observable fields. Being visible never grants a report."""
    if not body_view_available(state):
        return []
    current = 'protocol' in state['bridge']
    visible = []
    for row in state['perception']['bodies']:
        if (not isinstance(row, dict) or row.get('lineOfSight') is not True
                or type(row.get('parentId')) is not int or not 0 <= row['parentId'] <= 254):
            continue
        item = {'parentId': row['parentId'], 'lineOfSight': True}
        for key in ('x', 'y', 'distance'):
            if _valid_number(row.get(key)) and (key != 'distance' or row[key] >= 0):
                item[key] = row[key]
        for key, kind in (('instanceId', int), ('reported', bool)):
            if key in row:
                item[key] = row[key] if type(row[key]) is kind else None
        if 'reportable' in row:
            # Only historical observations may omit these fields. A current
            # snapshot needs an explicit unreported state and an instance.
            item['reportable'] = (
                row['reportable'] is True
                and (row.get('reported') is False or (not current and 'reported' not in row))
                and (type(row.get('instanceId')) is int or (not current and 'instanceId' not in row))
                and all(key in item for key in ('x', 'y', 'distance')))
        visible.append(item)
    return visible


def report_status(state: dict) -> dict:
    # A local button state cannot establish a victim, location or distance.
    report = state.get("report")
    flag = report.get("canReport") if isinstance(report, dict) else None
    return {"canReport": flag} if type(flag) is bool else {}


def reportable_bodies(state: dict) -> list[dict]:
    return sorted((row for row in bodies(state) if row.get('reportable') is True),
                  key=lambda row: row['distance'])


def identity_stamp(state: dict) -> tuple:
    """Revoke decisions on observed identity or eligibility changes, not motion."""
    if not body_view_available(state):
        return (False, ())
    return (True, tuple((row['parentId'], row.get('instanceId'), row.get('reported'),
                         row.get('reportable')) for row in bodies(state)))


def choose_report_body(state: dict) -> tuple[dict | None, str]:
    if not body_telemetry_available(state):
        return None, "body telemetry is missing"

    game = state.get("game")
    self_state = state.get("self")
    report = state.get("report")
    if not all(isinstance(section, dict) for section in (game, self_state, report)):
        return None, "report eligibility unavailable"

    if game.get("started") is not True:
        return None, "game is not started"
    if game.get("meeting") is not False:
        return None, "meeting is active" if game.get("meeting") is True else "meeting state unknown"
    if self_state.get("alive") is not True:
        return None, "local player is dead or unknown"
    if ('protocol' in state['bridge'] or 'connected' in self_state) and self_state.get('connected') is not True:
        return None, "local player disconnected or unknown"
    if self_state.get("canMove") is not True:
        return None, "local player cannot move"
    if report.get("canReport") is not True:
        return None, "bridge report guard not ready"

    if not body_view_available(state):
        return None, "body visibility unavailable"

    candidates = reportable_bodies(state)
    if not candidates:
        seen = bodies(state)
        if not seen:
            return None, "no visible bodies"
        return None, "visible bodies are not reportable"

    body = candidates[0]
    return body, (
        f"nearest reportable body parentId={body.get('parentId')} "
        f"distance={float(body.get('distance', 0.0)):.2f}"
    )


def report_request_payload(body: dict) -> dict:
    return {
        "action": "report_body",
        "parentId": int(body["parentId"]),
        "x": float(body["x"]),
        "y": float(body["y"]),
    }
