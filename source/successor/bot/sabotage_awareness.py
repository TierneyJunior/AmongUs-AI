"""Read-only, current public Skeld alert facts; unknown is never all-clear."""
from __future__ import annotations

import time
from typing import Any

VERSION = 1
SCOPE = 'stock-skeld-public-systems'
SYSTEMS = ('Electrical', 'Reactor', 'LifeSupp', 'Comms')
MAX_AGE_SECONDS = 2.0
SYSTEM_STATUSES = {'observed', 'missing-system', 'unsupported-system', 'read-error', 'not-observed'}
UNKNOWN_STATUSES = {'unsupported-map', 'unsupported-custom-map', 'custom-map-unavailable',
                    'not-in-round', 'meeting', 'no-ship', 'local-player-unavailable',
                    'unavailable-map', 'read-error', 'not-observed'}


def unknown(status: str = 'telemetry-unavailable') -> dict[str, Any]:
    allowed = UNKNOWN_STATUSES | {'telemetry-unavailable', 'invalid-telemetry', 'snapshot-mismatch',
                                  'stale', 'persisted-unverified', 'out-of-order'}
    if not isinstance(status, str) or status not in allowed:
        status = 'invalid-telemetry'
    return {'version': VERSION, 'scope': SCOPE, 'status': status, 'active': None,
            'mapId': None, 'shipInstanceId': None, 'contextToken': None,
            'stateSession': None, 'stateSequence': None, 'stateObservedAtUnixMs': None,
            'systems': [{'key': key, 'active': None, 'status': 'not-observed'} for key in SYSTEMS]}


def _string(value: object) -> str | None:
    return value if isinstance(value, str) and 0 < len(value) <= 128 and bool(value.strip()) else None


def _integer(value: object) -> int | None:
    return value if type(value) is int else None


def current_facts(facts: object, *, now: float | None = None) -> dict[str, Any]:
    """Re-expire normalized observations at read time, including idle controllers."""
    if not isinstance(facts, dict):
        return unknown()
    stamp = _integer(facts.get('stateObservedAtUnixMs'))
    if stamp is None or stamp <= 0:
        # Preserve explicit no-data explanations, not unverified active flags.
        return unknown(str(facts.get('status')) if facts.get('active') is None else 'invalid-telemetry')
    age = (time.time() if now is None else now) - stamp / 1000.0
    if not -0.5 <= age <= MAX_AGE_SECONDS:
        return unknown('stale')
    return facts


def summarize(state: dict, *, now: float | None = None) -> dict[str, Any]:
    if not isinstance(state, dict):
        return unknown('invalid-telemetry')
    bridge = state.get('bridge')
    if not isinstance(bridge, dict):
        return unknown()
    raw = state.get('sabotage')
    if _integer(bridge.get('sabotageTelemetryVersion')) != VERSION or not isinstance(raw, dict) or _integer(raw.get('version')) != VERSION:
        return unknown()
    if state.get('ready') is not True or raw.get('scope') != SCOPE:
        return unknown('invalid-telemetry')
    session = _string(bridge.get('stateSession'))
    sequence = _integer(bridge.get('stateSequence'))
    stamp = _integer(bridge.get('stateObservedAtUnixMs'))
    if (session is None or sequence is None or sequence <= 0 or stamp is None or stamp <= 0
            or _string(raw.get('stateSession')) != session
            or _integer(raw.get('stateSequence')) != sequence
            or _integer(raw.get('stateObservedAtUnixMs')) != stamp):
        return unknown('snapshot-mismatch')
    result = unknown()
    result.update(stateSession=session, stateSequence=sequence, stateObservedAtUnixMs=stamp,
                  mapId=_integer(raw.get('mapId')), shipInstanceId=_integer(raw.get('shipInstanceId')),
                  contextToken=_string(raw.get('contextToken')))
    status = raw.get('status')
    if not isinstance(status, str):
        return unknown('invalid-telemetry')
    if status in UNKNOWN_STATUSES:
        result['status'] = status
        return current_facts(result, now=now)
    game = state.get('game')
    if not isinstance(game, dict):
        return unknown('invalid-telemetry')
    if game.get('meeting') or not game.get('started'):
        return unknown('not-in-round')
    game_map = game.get('map')
    if not isinstance(game_map, dict) or result['mapId'] != 0 or _integer(game_map.get('id')) != 0:
        return unknown('unsupported-map')
    if status not in {'observed', 'partial'} or result['contextToken'] is None or result['shipInstanceId'] is None:
        return unknown('invalid-telemetry')
    raw_systems = raw.get('systems')
    if not isinstance(raw_systems, list):
        return unknown('invalid-telemetry')
    for target in result['systems']:
        matches = [item for item in raw_systems if isinstance(item, dict) and item.get('key') == target['key']]
        if len(matches) != 1:
            target['status'] = 'missing-system' if not matches else 'read-error'
            continue
        item = matches[0]
        item_status = item.get('status')
        active = item.get('active')
        if item_status == 'observed' and type(active) is bool:
            target.update(status='observed', active=active)
        else:
            target['status'] = item_status if isinstance(item_status, str) and item_status in SYSTEM_STATUSES - {'observed'} else 'read-error'
    complete = all(item['status'] == 'observed' for item in result['systems'])
    result['status'] = 'observed' if complete else 'partial'
    result['active'] = True if any(item['active'] is True for item in result['systems']) else False if complete else None
    return current_facts(result, now=now)


def print_status(state: dict) -> None:
    facts = summarize(state)
    print(f"Sabotage (read-only): status={facts['status']} active={facts['active']} mapId={facts['mapId']}")
    for item in facts['systems']:
        print(f"  {item['key']}: active={item['active']} status={item['status']}")
