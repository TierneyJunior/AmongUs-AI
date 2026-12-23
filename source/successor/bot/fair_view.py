"""Validate the bridge's current fair-view envelope before consuming its rows.

This is a consumer boundary, not evidence that the renderer is actually fair.
The current bridge reports unavailable; positive cases are synthetic until the
producer's rendering contract is independently validated.
"""

import math

from bridge_compatibility import SOURCE_BRIDGE_VERSION
from map_profiles import profile_for_state
from runtime_compatibility import supported_runtime
from wire_protocol import require_protocol

MAX_PLAYER_ROWS = 32


def _bound_context(state, bridge, local):
    # Keep pre-protocol replay unchanged. For current publications the renderer
    # flag alone cannot override a camera, lifecycle or compatibility conflict.
    if 'protocol' not in bridge and bridge.get('version') != SOURCE_BRIDGE_VERSION:
        return True
    game, player = state.get('game'), state.get('self')
    return (local.get('cameraValid') is True
            and type(game) is dict and game.get('started') is True
            and game.get('clientState') == 'Started' and game.get('meeting') is False
            and game.get('lobby') is False and type(player) is dict
            and player.get('alive') is True and player.get('connected') is True
            and supported_runtime(state.get('runtime')) and profile_for_state(state) is not None)


def available(state):
    if not isinstance(state, dict) or state.get('ready') is not True:
        return False
    bridge, view = state.get('bridge'), state.get('perception')
    if not isinstance(bridge, dict) or not isinstance(view, dict):
        return False
    local = view.get('localView')
    session, sequence, observed = (bridge.get('stateSession'), bridge.get('stateSequence'),
                                    bridge.get('stateObservedAtUnixMs'))
    return (type(bridge.get('fairWorldTelemetryVersion')) is int
            and bridge['fairWorldTelemetryVersion'] == 1
            and type(view.get('fairnessVersion')) is int and view['fairnessVersion'] == 1
            and view.get('available') is True and view.get('status') == 'ready'
            and isinstance(local, dict) and local.get('rendererContractVerified') is True
            and isinstance(session, str) and bool(session) and view.get('stateSession') == session
            and type(sequence) is int and sequence >= 0 and type(view.get('stateSequence')) is int
            and view['stateSequence'] == sequence
            and type(observed) is int and observed > 0 and type(view.get('stateObservedAtUnixMs')) is int
            and view['stateObservedAtUnixMs'] == observed and _bound_context(state, bridge, local))


def channel_available(state, field, limit):
    """A valid envelope alone cannot establish visibility or observed absence."""
    if not available(state):
        return False
    bridge = state['bridge']
    rows = state['perception'].get(field)
    if not isinstance(rows, list) or len(rows) > limit:
        return False
    # Pre-protocol snapshots remain usable by historical readers. A current
    # bridge cannot discard its protocol to evade a disabled capability.
    if 'protocol' in bridge or bridge.get('version') == SOURCE_BRIDGE_VERSION:
        try:
            protocol = require_protocol(state)
        except RuntimeError:
            return False
        if (bridge.get('version') != SOURCE_BRIDGE_VERSION
                or protocol['capabilities']['visible_' + field] is not True):
            return False
        # Filtering a conflicting identity down to zero rows would turn
        # uncertainty into apparent absence and preserve stale world memory.
        # Hidden rows never participate in identity checks.
        key = 'id' if field == 'players' else 'parentId'
        seen = set()
        for row in rows:
            if not isinstance(row, dict) or row.get('lineOfSight') is not True:
                continue
            identity = row.get(key)
            if type(identity) is not int or not 0 <= identity <= 254 or identity in seen:
                return False
            seen.add(identity)
    return True


def player_view_available(state):
    return channel_available(state, 'players', MAX_PLAYER_ROWS)


def players(state):
    if not player_view_available(state):
        return []
    rows = state['perception']['players']
    candidates = []
    for row in rows:
        if (not isinstance(row, dict) or row.get('lineOfSight') is not True
                or type(row.get('id')) is not int or not 0 <= row['id'] <= 254):
            continue
        clean = {'id': row['id']}
        name = row.get('name')
        if type(name) is str and len(name) <= 128:
            clean['name'] = name
        for key in ('alive', 'connected', 'eligible', 'lineOfSight'):
            if type(row.get(key)) is bool:
                clean[key] = row[key]
        for key in ('x', 'y', 'distance'):
            value = row.get(key)
            try:
                if type(value) in (int, float) and math.isfinite(value) and (key != 'distance' or value >= 0):
                    clean[key] = value
            except OverflowError:
                pass
        candidates.append(clean)
    # Never choose one of multiple visible rows with the same identity.
    # Invisible rows are excluded before this check, so they cannot suppress
    # a legitimate visible identity or influence a model decision.
    counts = {}
    for row in candidates:
        counts[row['id']] = counts.get(row['id'], 0) + 1
    return [row for row in candidates if counts[row['id']] == 1]


def identity_stamp(state):
    """Bind a decision to the identities and eligibility in its admitted view.

    Coordinates intentionally remain fresh action-time data: including them
    here would retire every inference when an observed player moves. A missing
    verified view differs from an admitted view with no visible players.
    """
    if not player_view_available(state):
        return (False, ())
    return (True, tuple((p['id'], p.get('name'), p.get('alive'),
                         p.get('connected'), p.get('eligible'))
                        for p in players(state)))
