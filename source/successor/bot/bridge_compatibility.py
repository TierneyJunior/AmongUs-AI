"""Reviewed wire compatibility, separate from exact local artifact versions.

No open-ended version ranges: adding a bridge release requires reviewing this
contract and its feature gates. This module does not certify live gameplay.
"""
from __future__ import annotations

from typing import Any

SOURCE_BRIDGE_VERSION = '0.5.38'
# A separately guarded partial profile; old .38 builds lack the required native guard.
NICE_GUESSER_RELEASES = frozenset({'0.5.38'})
DOOMSAYER_RELEASES = frozenset({'0.5.38'})
# Independent plain EvilGuesser contract; matching release alone is insufficient.
EVIL_GUESSER_RELEASES = frozenset({'0.5.38'})
# 0.1.3 is the original basic move/stop loop. 0.2.1 is the historical
# navigation/parsed-movement-ACK interface. 0.4.x retains those interfaces;
# 0.4.1 introduced the guarded execution snapshot envelope.
NAVIGATION_RELEASES = frozenset({'0.2.1', '0.4.0', '0.4.1', '0.4.2', '0.4.3', '0.4.4', '0.5.0', '0.5.1', '0.5.2', '0.5.3', '0.5.4', '0.5.5', '0.5.6', '0.5.7', '0.5.8', '0.5.9', '0.5.10', '0.5.11', '0.5.12', '0.5.13', '0.5.14', '0.5.15', '0.5.16','0.5.17','0.5.18','0.5.19','0.5.20','0.5.21','0.5.22','0.5.23','0.5.24','0.5.25','0.5.26','0.5.27','0.5.28','0.5.29','0.5.30','0.5.31','0.5.32','0.5.33','0.5.34','0.5.35','0.5.36','0.5.37','0.5.38'})
INQUIRER_RELEASES=frozenset({'0.5.38'})
FEATURE_RELEASES = {
    'normal_inquirer_chooser': INQUIRER_RELEASES,
    'normal_imitator_button': frozenset({'0.5.38'}),
    'normal_inspector_button': frozenset({'0.5.38'}),
    'normal_markseeker_button': frozenset({'0.5.38'}),
    'normal_retributionist_button': frozenset({'0.5.38'}),
    'engineer_input': frozenset({'0.5.38'}),
    'normal_changeling_chooser': frozenset({'0.5.37','0.5.38'}),
    'normal_swapper_button': frozenset({'0.5.36','0.5.37','0.5.38'}),
    'last_seen_frame_capture': frozenset({'0.5.35','0.5.36','0.5.37','0.5.38'}),
    'semantic_perception': frozenset({'0.5.34','0.5.35','0.5.36','0.5.37','0.5.38'}),
    'actor_frame_capture': frozenset({'0.5.34','0.5.35','0.5.36','0.5.37','0.5.38'}),
    # Existing capture/provider contracts retain .33/.34 and additionally admit .35.
    'chat_frame_capture': frozenset({'0.5.33','0.5.34','0.5.35','0.5.36','0.5.37','0.5.38'}),
    'local_vision_provider': frozenset({'0.5.33','0.5.34','0.5.35','0.5.36','0.5.37','0.5.38'}),
    # The existing memory contract intentionally remains compatible with .32.
    'provenance_memory': frozenset({'0.5.32','0.5.33','0.5.34','0.5.35','0.5.36','0.5.37','0.5.38'}),
    'normal_nemesis_button': frozenset({'0.5.31','0.5.32','0.5.33','0.5.34','0.5.35','0.5.36','0.5.37','0.5.38'}),
    'normal_councillor_button': frozenset({'0.5.30','0.5.31','0.5.32','0.5.33','0.5.34','0.5.35','0.5.36','0.5.37','0.5.38'}),
    'normal_meeting_button': frozenset({'0.5.29','0.5.30','0.5.31','0.5.32','0.5.33','0.5.34','0.5.35','0.5.36','0.5.37','0.5.38'}),
    'shields_input': frozenset({'0.5.25','0.5.26','0.5.27','0.5.28','0.5.29','0.5.30','0.5.31','0.5.32','0.5.33','0.5.34','0.5.35','0.5.36','0.5.37','0.5.38'}),
    'data_transfer_input': frozenset({'0.5.24','0.5.25','0.5.26','0.5.27','0.5.28','0.5.29','0.5.30','0.5.31','0.5.32','0.5.33','0.5.34','0.5.35','0.5.36','0.5.37','0.5.38'}),
    'scan_observation': frozenset({'0.5.23','0.5.24','0.5.25','0.5.26','0.5.27','0.5.28','0.5.29','0.5.30','0.5.31','0.5.32','0.5.33','0.5.34','0.5.35','0.5.36','0.5.37','0.5.38'}),
    'ghost_protect_input': frozenset({'0.5.19','0.5.20','0.5.21','0.5.22','0.5.23','0.5.24','0.5.25','0.5.26','0.5.27','0.5.28','0.5.29','0.5.30','0.5.31','0.5.32','0.5.33','0.5.34','0.5.35','0.5.36','0.5.37','0.5.38'}),
    'shapeshift_input': frozenset({'0.5.18','0.5.19','0.5.20','0.5.21','0.5.22','0.5.23','0.5.24','0.5.25','0.5.26','0.5.27','0.5.28','0.5.29','0.5.30','0.5.31','0.5.32','0.5.33','0.5.34','0.5.35','0.5.36','0.5.37','0.5.38'}),
    'phantom_input': frozenset({'0.5.17','0.5.18','0.5.19','0.5.20','0.5.21','0.5.22','0.5.23','0.5.24','0.5.25','0.5.26','0.5.27','0.5.28','0.5.29','0.5.30','0.5.31','0.5.32','0.5.33','0.5.34','0.5.35','0.5.36','0.5.37','0.5.38'}),
    'pet_input': frozenset({'0.5.16','0.5.17','0.5.18','0.5.19','0.5.20','0.5.21','0.5.22','0.5.23','0.5.24','0.5.25','0.5.26','0.5.27','0.5.28','0.5.29','0.5.30','0.5.31','0.5.32','0.5.33','0.5.34','0.5.35','0.5.36','0.5.37','0.5.38'}),
    'manual_ui_observer': frozenset({'0.5.14', '0.5.15', '0.5.16','0.5.17','0.5.18','0.5.19','0.5.20','0.5.21','0.5.22','0.5.23','0.5.24','0.5.25','0.5.26','0.5.27','0.5.28','0.5.29','0.5.30','0.5.31','0.5.32','0.5.33','0.5.34','0.5.35','0.5.36','0.5.37','0.5.38'}),
    'vent_input': frozenset({'0.5.13', '0.5.14', '0.5.15', '0.5.16','0.5.17','0.5.18','0.5.19','0.5.20','0.5.21','0.5.22','0.5.23','0.5.24','0.5.25','0.5.26','0.5.27','0.5.28','0.5.29','0.5.30','0.5.31','0.5.32','0.5.33','0.5.34','0.5.35','0.5.36','0.5.37','0.5.38'}),
    'native_intents': frozenset({'0.5.12', '0.5.13', '0.5.14', '0.5.15', '0.5.16','0.5.17','0.5.18','0.5.19','0.5.20','0.5.21','0.5.22','0.5.23','0.5.24','0.5.25','0.5.26','0.5.27','0.5.28','0.5.29','0.5.30','0.5.31','0.5.32','0.5.33','0.5.34','0.5.35','0.5.36','0.5.37','0.5.38'}),
    'lights_sabotage': frozenset({'0.5.11', '0.5.12', '0.5.13', '0.5.14', '0.5.15', '0.5.16','0.5.17','0.5.18','0.5.19','0.5.20','0.5.21','0.5.22','0.5.23','0.5.24','0.5.25','0.5.26','0.5.27','0.5.28','0.5.29','0.5.30','0.5.31','0.5.32','0.5.33','0.5.34','0.5.35','0.5.36','0.5.37','0.5.38'}),
    'sabotage_map_input': frozenset({'0.5.10', '0.5.11', '0.5.12', '0.5.13', '0.5.14', '0.5.15', '0.5.16','0.5.17','0.5.18','0.5.19','0.5.20','0.5.21','0.5.22','0.5.23','0.5.24','0.5.25','0.5.26','0.5.27','0.5.28','0.5.29','0.5.30','0.5.31','0.5.32','0.5.33','0.5.34','0.5.35','0.5.36','0.5.37','0.5.38'}),
    'social_strategy': frozenset({'0.5.9', '0.5.10', '0.5.11', '0.5.12', '0.5.13', '0.5.14', '0.5.15', '0.5.16','0.5.17','0.5.18','0.5.19','0.5.20','0.5.21','0.5.22','0.5.23','0.5.24','0.5.25','0.5.26','0.5.27','0.5.28','0.5.29','0.5.30','0.5.31','0.5.32','0.5.33','0.5.34','0.5.35','0.5.36','0.5.37','0.5.38'}),
    'game_view_capture': frozenset({'0.5.8', '0.5.9', '0.5.10', '0.5.11', '0.5.12', '0.5.13', '0.5.14', '0.5.15', '0.5.16','0.5.17','0.5.18','0.5.19','0.5.20','0.5.21','0.5.22','0.5.23','0.5.24','0.5.25','0.5.26','0.5.27','0.5.28','0.5.29','0.5.30','0.5.31','0.5.32','0.5.33','0.5.34','0.5.35','0.5.36','0.5.37','0.5.38'}),
    'meeting_roles': frozenset({'0.5.7', '0.5.8', '0.5.9', '0.5.10', '0.5.11', '0.5.12', '0.5.13', '0.5.14', '0.5.15', '0.5.16','0.5.17','0.5.18','0.5.19','0.5.20','0.5.21','0.5.22','0.5.23','0.5.24','0.5.25','0.5.26','0.5.27','0.5.28','0.5.29','0.5.30','0.5.31','0.5.32','0.5.33','0.5.34','0.5.35','0.5.36','0.5.37','0.5.38'}),
    'repairs': frozenset({'0.5.6', '0.5.7', '0.5.8', '0.5.9', '0.5.10', '0.5.11', '0.5.12', '0.5.13', '0.5.14', '0.5.15', '0.5.16','0.5.17','0.5.18','0.5.19','0.5.20','0.5.21','0.5.22','0.5.23','0.5.24','0.5.25','0.5.26','0.5.27','0.5.28','0.5.29','0.5.30','0.5.31','0.5.32','0.5.33','0.5.34','0.5.35','0.5.36','0.5.37','0.5.38'}),
    'hud_actions': frozenset({'0.5.5', '0.5.6', '0.5.7', '0.5.8', '0.5.9', '0.5.10', '0.5.11', '0.5.12', '0.5.13', '0.5.14', '0.5.15', '0.5.16','0.5.17','0.5.18','0.5.19','0.5.20','0.5.21','0.5.22','0.5.23','0.5.24','0.5.25','0.5.26','0.5.27','0.5.28','0.5.29','0.5.30','0.5.31','0.5.32','0.5.33','0.5.34','0.5.35','0.5.36','0.5.37','0.5.38'}),
    'guarded_tasks': frozenset({'0.5.3', '0.5.4', '0.5.5', '0.5.6', '0.5.7', '0.5.8', '0.5.9', '0.5.10', '0.5.11', '0.5.12', '0.5.13', '0.5.14', '0.5.15', '0.5.16','0.5.17','0.5.18','0.5.19','0.5.20','0.5.21','0.5.22','0.5.23','0.5.24','0.5.25','0.5.26','0.5.27','0.5.28','0.5.29','0.5.30','0.5.31','0.5.32','0.5.33','0.5.34','0.5.35','0.5.36','0.5.37','0.5.38'}),
    'continuous_session': frozenset({'0.5.4', '0.5.5', '0.5.6', '0.5.7', '0.5.8', '0.5.9', '0.5.10', '0.5.11', '0.5.12', '0.5.13', '0.5.14', '0.5.15', '0.5.16','0.5.17','0.5.18','0.5.19','0.5.20','0.5.21','0.5.22','0.5.23','0.5.24','0.5.25','0.5.26','0.5.27','0.5.28','0.5.29','0.5.30','0.5.31','0.5.32','0.5.33','0.5.34','0.5.35','0.5.36','0.5.37','0.5.38'}),
    'basic_movement': NAVIGATION_RELEASES | {'0.1.3'},
    'movement_ack': NAVIGATION_RELEASES,
    'navigation': NAVIGATION_RELEASES,
    'guarded_freshness': frozenset({'0.4.1', '0.4.2', '0.4.3', '0.4.4', '0.5.0', '0.5.1', '0.5.2', '0.5.3', '0.5.4', '0.5.5', '0.5.6', '0.5.7', '0.5.8', '0.5.9', '0.5.10', '0.5.11', '0.5.12', '0.5.13', '0.5.14', '0.5.15', '0.5.16','0.5.17','0.5.18','0.5.19','0.5.20','0.5.21','0.5.22','0.5.23','0.5.24','0.5.25','0.5.26','0.5.27','0.5.28','0.5.29','0.5.30','0.5.31','0.5.32','0.5.33','0.5.34','0.5.35','0.5.36','0.5.37','0.5.38'}),
}


def require_bridge(state: dict, feature: str) -> str:
    allowed = FEATURE_RELEASES[feature]
    bridge = state.get('bridge') if isinstance(state, dict) else None
    version = bridge.get('version') if isinstance(bridge, dict) else None
    if not isinstance(version, str) or version not in allowed:
        raise RuntimeError(
            f"Unsupported bridge {version!r} for {feature}; this Python checkout targets "
            f"{SOURCE_BRIDGE_VERSION}. Reviewed releases: {', '.join(sorted(allowed))}. "
            "Close Among Us, use the matching bridge/Python checkout, rebuild, and relaunch. "
            "A newer or missing version is not assumed compatible."
        )
    if 'protocol' in bridge:
        from wire_protocol import require_protocol
        require_protocol(state, feature)
    return version


def require_telemetry(state: dict, field: str, minimum: int, message: str) -> None:
    bridge = state.get('bridge') or {}
    value = bridge.get(field) if isinstance(bridge, dict) else None
    if type(value) is not int or value < minimum:
        raise RuntimeError(message)


def navigation_cache_identity(state: dict, scope: str, connection_id: str) -> dict[str, Any]:
    """Never relabel an old graph as produced by the Python target version.

    Bridges predating session telemetry get an ephemeral connection identity,
    so their disk cache cannot be reused across reconnections/processes.
    """
    version = require_bridge(state, 'navigation')
    return _navigation_cache_identity(state, scope, connection_id, version)


def static_navigation_cache_identity(state: dict, scope: str, connection_id: str) -> dict[str, Any]:
    """Identity for the explicit own-motion contract, never live geometry."""
    version = require_bridge(state, 'basic_movement')
    policy = state.get('navigationPolicy') if isinstance(state, dict) else None
    if (version != SOURCE_BRIDGE_VERSION or not isinstance(policy, dict)
            or type(policy.get('version')) is not int or policy['version'] != 1
            or policy.get('sourceContract') != 'static-map-own-motion-v1'
            or policy.get('mapKnowledge') != 'static-profile-hints'
            or policy.get('feedback') != 'own-position-only'
            or any(policy.get(key) is not False for key in
                   ('liveGeometryAvailable', 'colliderScanAvailable', 'clearanceVerified'))):
        raise RuntimeError('static navigation policy unavailable')
    return _navigation_cache_identity(state, scope, connection_id, version)


def _navigation_cache_identity(state, scope, connection_id, version):
    bridge = state['bridge']
    game = state.get('game') or {}
    map_state = game.get('map') or {}
    self_state = state.get('self') or {}
    session = bridge.get('stateSession')
    if not isinstance(session, str) or not session.strip():
        session = f'connection:{connection_id}'
    return {
        'bridgeVersion': version,
        'bridgeSession': session,
        'scope': scope,
        'mapId': map_state.get('id') if type(map_state.get('id')) is int else None,
        'mapType': str(map_state.get('type') or ''),
        'started': bool(game.get('started')),
        'meeting': bool(game.get('meeting')),
        'localPlayerId': self_state.get('id') if type(self_state.get('id')) is int else None,
    }

# Exact singleton composition and shared native transaction fence.
ADDON_GUESSER_RELEASES = frozenset({'0.5.38'})
