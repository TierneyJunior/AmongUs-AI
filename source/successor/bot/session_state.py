"""Coherent phase-layer snapshots without mistaking postfix gaps for transitions."""
from __future__ import annotations
import time
import own_objective_policy
from bridge_compatibility import FEATURE_RELEASES, SOURCE_BRIDGE_VERSION, require_bridge
from map_profiles import profile_for_state
from session_io import SkillCancelled

def phase(state):
    if not isinstance(state,dict) or state.get('ready') is not True:return 'unavailable'
    game=state.get('game') or {}
    if game.get('meeting') is True:return 'meeting'
    client=game.get('clientState')
    if client=='Ended':return 'results'
    if client=='Joined' and game.get('lobby') is True:return 'lobby'
    if client=='Started' and game.get('started') is True:return 'gameplay'
    return 'unavailable'


def fresh(state):
    require_bridge(state,'continuous_session')
    for section in ('game','self'):
        if not isinstance(state.get(section),dict):raise RuntimeError('invalid session section')
    bridge=state.get('bridge') or {}
    stamp=bridge.get('stateObservedAtUnixMs')
    if (type(bridge.get('stateSequence')) is not int or bridge['stateSequence']<=0
            or not isinstance(bridge.get('stateSession'),str) or not bridge['stateSession']
            or type(stamp) is not int or not -.5<=time.time()-stamp/1000<=2
            or type(bridge.get('gameLifecycleVersion')) is not int or bridge['gameLifecycleVersion']!=1):
        raise RuntimeError('fresh session lifecycle metadata unavailable')


def lifecycle(state,profile=None):
    bridge=state.get('bridge') or {};player=state.get('self') or {};role=state.get('role') or {}
    meeting=state.get('meeting') or {};chat=state.get('chat') or {}
    profile=profile if profile is not None and profile.matches(state) else profile_for_state(state)
    connection=player.get('connected')
    connection_identity=('bool',connection) if type(connection) is bool else ('invalid',None)
    result = (bridge.get('stateSession'),phase(state),player.get('id'),player.get('alive'),
            role.get('executionContextToken'),tuple(profile.identity.values()) if profile else None,
            meeting.get('meetingToken') if phase(state)=='meeting' else None,
            chat.get('executionContextToken') if phase(state) in ('lobby','meeting') else None,
            ghost_lifecycle(state),own_objective_policy.identity(state))
    if 'protocol' in bridge:
        result += (('connection',connection_identity),)
        if phase(state)=='meeting':
            import meeting_awareness
            wire=bridge.get('protocol')
            caps=wire.get('capabilities') if type(wire) is dict else None
            caps=caps if type(caps) is dict else {}
            result += (('meeting-access', meeting_awareness.focused_participant(state),
                        caps.get('chat') is True, caps.get('vote') is True),)
    import loyal_task_compatibility
    if loyal_task_compatibility.applies(state):
        return result + (('loyal-task-compatibility',loyal_task_compatibility.lifecycle_token(state)),)
    import tiebreaker_task_compatibility
    if tiebreaker_task_compatibility.applies(state):
        return result + (('tiebreaker-task-compatibility',tiebreaker_task_compatibility.lifecycle_token(state)),)
    import anchor_blind_shy_task_compatibility
    if anchor_blind_shy_task_compatibility.applies(state):
        return result + (('anchor-blind-shy-task-compatibility',anchor_blind_shy_task_compatibility.lifecycle_token(state)),)
    import banana_man_messenger_necroview_task_compatibility
    if banana_man_messenger_necroview_task_compatibility.applies(state):
        return result + (('banana-man-messenger-necroview-task-compatibility',banana_man_messenger_necroview_task_compatibility.lifecycle_token(state)),)
    import registered_crew_task_compatibility
    if registered_crew_task_compatibility.applies(state):
        return result + (('registered-crew-task-compatibility',registered_crew_task_compatibility.lifecycle_token(state)),)
    return result



def ghost_lifecycle(state):
    bridge = state.get('bridge') or {}
    if bridge.get('version') not in FEATURE_RELEASES['ghost_protect_input']:
        return None
    import ghost_protect_skill
    value = ghost_protect_skill.contract(state)
    if value is None:
        return None
    return tuple(value.get(k) for k in ('roundToken', 'assignmentToken',
        'assignedGhostRole', 'localPlayerId', 'identityKnown', 'assignmentAvailable', 'ownDead', 'ownerType'))


def _task_layers_coherent(state, bridge):
    tasks=state.get('tasks');execution=state.get('taskExecution')
    return (type(bridge.get('taskActionGuardVersion')) is int and bridge['taskActionGuardVersion']==1
            and isinstance(tasks,dict) and isinstance(tasks.get('items'),list)
            and isinstance(execution,dict) and type(execution.get('version')) is int and execution['version']==1
            and isinstance(execution.get('contextToken'),str) and bool(execution['contextToken'])
            and isinstance(execution.get('panelIds'),list))


def coherent(state):
    current=phase(state)
    if current in ('results','unavailable'):return True
    bridge=state.get('bridge') or {};role=state.get('role') or {}
    version=bridge.get('version') if isinstance(bridge,dict) else None
    if not isinstance(version,str) or version not in FEATURE_RELEASES['continuous_session']:return False
    if version in FEATURE_RELEASES['native_intents']:
        import native_intent
        if native_intent.token(state) is None:return False
    if not isinstance(role,dict) or not isinstance(role.get('executionContextToken'),str) or not role['executionContextToken']:
        return False
    if version in FEATURE_RELEASES['social_strategy']:
        import social_reasoning
        if social_reasoning.role_token(state) is None:return False
    if 'protocol' in bridge:
        # The focused profile does not install historical experimental role,
        # vent, HUD or sabotage-input hooks. Its capabilities are admission
        # claims, not proof that any action or role is safe to execute.
        from wire_protocol import require_protocol
        try:
            require_protocol(state,'continuous_session')
            if current=='meeting' and version!=SOURCE_BRIDGE_VERSION:return False
            if current=='gameplay':
                require_protocol(state,'guarded_tasks')
                require_protocol(state,'repairs')
                import repair_skill
                return repair_skill.contract(state) is not None and _task_layers_coherent(state,bridge)
        except RuntimeError:
            return False
    # The core catalog omits BodyAwarenessPatch and RoleAwarenessTelemetryPatch.
    # Their ghost and meeting-role contracts only apply to the legacy route.
    if current in ('gameplay','meeting') and 'protocol' not in bridge:
        if version in FEATURE_RELEASES['ghost_protect_input']:
            import ghost_protect_skill
            if ghost_protect_skill.contract(state) is None:return False
    if current=='gameplay':
        if version in FEATURE_RELEASES['engineer_input']:
            import engineer_skill
            if engineer_skill.contract(state) is None:return False
        if version in FEATURE_RELEASES['shapeshift_input']:
            import shapeshift_skill
            if shapeshift_skill.contract(state) is None:return False
        if version in FEATURE_RELEASES['phantom_input']:
            import phantom_skill
            if phantom_skill.contract(state) is None:return False
        if version in FEATURE_RELEASES['pet_input']:
            import pet_skill
            if pet_skill.contract(state) is None:return False
        if version in FEATURE_RELEASES['lights_sabotage']:
            import sabotage_skill
            if sabotage_skill.contract(state) is None:return False
        if bridge.get('version') in FEATURE_RELEASES['hud_actions']:
            hud=state.get('hudActions');perception=state.get('perception')
            if (type(bridge.get('hudActionGuardVersion')) is not int or bridge.get('hudActionGuardVersion') != 1
                    or type(bridge.get('fairWorldTelemetryVersion')) is not int or bridge.get('fairWorldTelemetryVersion') != 1
                    or not isinstance(hud,dict) or type(hud.get('version')) is not int or hud.get('version') != 1
                    or not all(isinstance(hud.get(key),dict) for key in ('kill','report'))
                    or not isinstance(perception,dict) or type(perception.get('fairnessVersion')) is not int or perception.get('fairnessVersion') != 1):return False
        if bridge.get('version') in FEATURE_RELEASES['repairs']:
            import repair_skill
            if repair_skill.contract(state) is None:return False
        if bridge.get('version') in FEATURE_RELEASES['vent_input']:
            import vent_skill
            if vent_skill.contract(state) is None:return False
        return _task_layers_coherent(state,bridge)
    chat=state.get('chat')
    if (type(bridge.get('chatTelemetryVersion')) is not int or bridge.get('chatTelemetryVersion')!=2 or not isinstance(chat,dict)
            or not isinstance(chat.get('executionContextToken'),str) or not chat['executionContextToken']):return False
    if current=='meeting':
        if ('protocol' not in bridge and version in FEATURE_RELEASES['meeting_roles']
                and (type(bridge.get('meetingRoleGuardVersion')) is not int
                     or bridge['meetingRoleGuardVersion']!=1)):return False
        meeting=state.get('meeting')
        return (type(bridge.get('meetingTelemetryVersion')) is int and bridge['meetingTelemetryVersion']==2 and isinstance(meeting,dict)
                and meeting.get('active') is True and isinstance(meeting.get('meetingToken'),str)
                and bool(meeting['meetingToken']))
    return True


def explicit_interruption(original,current):
    # Missing layers are not evidence of change; explicit phase/identity values are.
    for section,keys in (('bridge',('stateSession',)),('self',('id','alive')),
                         ('game',('meeting','clientState')),('role',('executionContextToken','available','localEligible','localPlayerId','roleName','roleId','roleClass','faction','subRoles','roundContextToken'))):
        before=original.get(section);after=current.get(section)
        if not isinstance(before,dict) or not isinstance(after,dict):continue
        for key in keys:
            if (key in before and key in after and after[key] is not None
                    and (before[key]!=after[key] or section=='role' and key=='localEligible'
                         and type(before[key]) is not type(after[key]))):return True
    before_ghost=ghost_lifecycle(original);after_ghost=ghost_lifecycle(current)
    if before_ghost is not None and after_ghost is not None and before_ghost!=after_ghost:return True
    player=current.get('self') or {}
    if player.get('disconnected') is True or player.get('connected') is False:return True
    before=(original.get('game') or {}).get('map');after=(current.get('game') or {}).get('map')
    if isinstance(before,dict) and isinstance(after,dict):
        if any(key in before and key in after and before[key]!=after[key] for key in ('id','type')):return True
    return False


def read_coherent(reader,original,check,*,timeout=.35):
    deadline=time.monotonic()+timeout
    while True:
        check();state=reader();fresh(state)
        if explicit_interruption(original,state):raise SkillCancelled('explicit phase/identity interruption')
        # A focused action begun with an eligible owner cannot continue through
        # an unverified eligibility gap, even if other layers are coherent.
        # This retires the action; it does not assert that the player changed.
        old_bridge=original.get('bridge') if isinstance(original,dict) else None
        old_role=original.get('role') if isinstance(original,dict) else None
        role=state.get('role') if isinstance(state,dict) else None
        if isinstance(old_bridge,dict) and 'protocol' in old_bridge:
            from wire_protocol import require_protocol
            try:require_protocol(state,'continuous_session')
            except RuntimeError:raise SkillCancelled('focused protocol unavailable') from None
            if phase(original)=='gameplay':
                old_self=original.get('self');new_self=state.get('self')
                new_game=state.get('game')
                # A missing value is not a transition, but it is also not
                # authority to continue a pending focused gameplay action.
                if (not isinstance(old_self,dict) or not isinstance(new_self,dict)
                        or type(old_self.get('id')) is not int or type(new_self.get('id')) is not int
                        or old_self['id']!=new_self['id']
                        or type(old_self.get('alive')) is not bool or type(new_self.get('alive')) is not bool
                        or old_self['alive'] is not new_self['alive']
                        or old_self.get('connected') is not True or new_self.get('connected') is not True
                        or not isinstance(new_game,dict) or new_game.get('meeting') is not False
                        or new_game.get('started') is not True or new_game.get('clientState')!='Started'):
                    raise SkillCancelled('focused gameplay identity or phase unavailable')
            if (isinstance(old_role,dict) and old_role.get('localEligible') is True
                    and (not isinstance(role,dict) or role.get('localEligible') is not True)):
                raise SkillCancelled('focused owner eligibility unavailable')
            # Previously admitted role evidence must remain complete and bound
            # to the same player and round on each action-time refresh.
            if (isinstance(old_role,dict) and old_role.get('available') is True
                    and (not isinstance(role,dict) or role.get('available') is not True
                         or own_objective_policy.identity(state)!=own_objective_policy.identity(original))):
                raise SkillCancelled('focused role evidence unavailable or changed')
        if coherent(state):check(state);return state
        if time.monotonic()>=deadline:raise RuntimeError('phase telemetry layers did not become coherent')
        time.sleep(.01)
