"""Exact owner-intent wire contract for normal HUD and role queues only."""
from __future__ import annotations
import copy
import uuid
from bridge_compatibility import FEATURE_RELEASES

ACTIONS=frozenset({'terrorist_self_vote_select','terrorist_self_vote_confirm','kill','report','open_sabotage_map','hold_sabotage_map','close_sabotage_map','sabotage_lights','role_action','vent_enter','vent_exit','pet','alchemist_drink','alchemist_vent','phantom_start','phantom_reveal','shapeshift_open','shapeshift_hold','shapeshift_select','shapeshift_cancel','engineer_ability','vitals_open','vitals_close','tracker_track','ghost_protect','task_ui_click','solve_data','shield_ui_click','memory_ui_click','sweep_ui_arm'})

def valid_token(value):
    if not isinstance(value,str) or len(value)!=32:return False
    try:uuid.UUID(hex=value);return True
    except ValueError:return False

def supported(state):
    bridge=state.get('bridge') if isinstance(state,dict) else None
    version=bridge.get('version') if isinstance(bridge,dict) else None
    return isinstance(version,str) and version in FEATURE_RELEASES['native_intents']

def token(state):
    bridge=state.get('bridge') if isinstance(state,dict) else None
    if not isinstance(bridge,dict) or type(bridge.get('nativeIntentVersion')) is not int or bridge['nativeIntentVersion']!=1:return None
    value=bridge.get('intentContextToken')
    return value if valid_token(value) else None

def attach(state,payload):
    result=copy.deepcopy(payload)
    if result.get('action') in ACTIONS and supported(state):
        current=token(state)
        if current is None:raise RuntimeError('native action intent unavailable; use a persistent matching bridge reader')
        result['intentToken']=current
    return result
