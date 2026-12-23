"""Explicitly registered own singleton Crew ordinary-task compatibility, not task installation or action permission.

Global addon/objective classification stays unresolved. Ordinary task selection
still needs the original model decision and every existing task/panel guard.
"""
import native_intent
from bridge_compatibility import SOURCE_BRIDGE_VERSION
from map_profiles import profile_for_state

REVISION='ce23f0d050f617a59507e5bb0fbfff751d4b5134'
from crew_task_compatibility_specs import PROFILES


def _selection(state):
    role=state.get('role') if isinstance(state,dict) else None
    addons=role.get('subRoles') if isinstance(role,dict) else None
    if (not isinstance(addons,list) or len(addons)!=1
            or not isinstance(addons[0],str) or addons[0] not in PROFILES):return None
    return addons[0]


def applies(state):
    role=state.get('role') if isinstance(state,dict) else None
    return isinstance(role,dict) and role.get('roleName')=='Crewmate' and _selection(state) is not None


def _receipt(state):
    if not isinstance(state,dict):return None
    bridge,role,own,game,execution=(state.get(k) for k in ('bridge','role','self','game','taskExecution'))
    if not all(isinstance(x,dict) for x in (bridge,role,own,game,execution)):return None
    value=execution.get('registeredCrewTaskCompatibility')
    if not isinstance(value,dict):return None
    addon=_selection(state)
    if addon is None:return None
    addon_value,contract,configuration_basis,source_type=PROFILES[addon]
    profile=profile_for_state(state)
    if (state.get('ready') is not True or bridge.get('version')!=SOURCE_BRIDGE_VERSION
            or profile is None or profile.map_id!=0 or profile.map_type!='Skeld'
            or game.get('started') is not True or game.get('meeting') is not False
            or game.get('clientState')!='Started' or own.get('alive') is not True
            or role.get('available') is not True or role.get('localEligible') is not True
            or role.get('visibility')!='local' or role.get('roleName')!='Crewmate'
            or role.get('roleId')!='Crewmate' or role.get('roleClass')!='EHR.Roles.VanillaRole'
            or not isinstance(role.get('faction'),str)
            or role['faction'].casefold() not in ('crew','crewmate')
            or type(value.get('version')) is not int or value['version']!=1 or value.get('available') is not True
            or value.get('sourceRevision')!=REVISION or value.get('sourceContract')!=contract
            or value.get('hostLocal') is not True or value.get('normalTaskCompatibility') is not True
            or value.get('roleName')!='Crewmate' or value.get('addon')!=addon or value.get('nativeBasis')!='Crewmate'
            or type(value.get('addonValue')) is not int or value['addonValue']!=addon_value
            or value.get('addonSourceType')!=source_type
            or value.get('configurationBasis')!=configuration_basis
            or any(value.get(k) is not False for k in ('taskInstallationProven','grantsNativeControls','historyEligible'))
            or type(value.get('localPlayerId')) is not int or type(own.get('id')) is not int
            or type(role.get('localPlayerId')) is not int
            or value['localPlayerId']!=own['id'] or value['localPlayerId']!=role['localPlayerId']
            or value.get('stateSession')!=bridge.get('stateSession')
            or value.get('roleContextToken')!=role.get('executionContextToken')
            or type(execution.get('version')) is not int or execution['version']!=1
            or value.get('taskContextToken')!=execution.get('contextToken')
            or not all(native_intent.valid_token(value.get(k)) for k in
                ('contextToken','taskContextToken','roleContextToken','stateSession'))
            or type(bridge.get('stateObservedAtUnixMs')) is not int
            or type(value.get('observedAtUnixMs')) is not int
            or value['observedAtUnixMs']!=bridge['stateObservedAtUnixMs']):return None
    return value


def lifecycle_token(state):
    # Immutable historical identity, deliberately not wall-clock freshness.
    # This is only a cancellation/sealing key, never action admission.
    value=_receipt(state)
    return value['contextToken'] if value is not None else None


def observation(state):
    from session_state import fresh
    try:fresh(state)
    except (RuntimeError,ValueError,TypeError,AttributeError):return None
    value=_receipt(state)
    if value is None:return None
    return {'addon':value['addon'],'contextToken':value['contextToken'],'sourceRevision':REVISION,
        'normalTaskCompatibility':True,'taskInstallationProven':False,
        'grantsNativeControls':False,'historyEligible':False}
