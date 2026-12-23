"""Pure own-dead objective projection; no action dispatch or hidden state reads.

Assignment tokens are validated internally and never included in this prompt-facing
projection. Ghost team masks describe assignability, not a replacement allegiance.
"""
from __future__ import annotations

import time

import role_encyclopedia
import own_objective_policy
import ghost_role_policy

OBJECTIVES = {
    'GA': 'Use your assigned ghost protection role to help prevent kills, subject to the normal input guards. A press does not prove protection.',
    'Warden': 'Use your assigned ghost role to offer temporary speed support. Recipient notification, eligibility and effect remain unknown unless normally observed.',
    'Minion': 'Pursue your assigned ghost blinding ability under your legitimate role rules. Do not infer another player’s team or vision.',
    'Bloodmoon': 'Pursue your assigned ghost delayed-elimination ability. Target selection, protections and delayed outcome remain unknown unless normally observed.',
    'MeetingAngel': 'Pursue your assigned ghost vote-protection ability under configured meeting limits. Do not infer target allegiance or successful vote protection.',
    'Facilitator': 'Pursue your assigned ghost role of helping Coven receive the Necronomicon. Do not infer who is Coven or whether the transfer succeeded.',
    'Shade': 'Pursue the additional Shade marking win alongside your original composed win condition. This does not override the original objective. Do not infer hidden marks or survivor coverage.',
    'Haunter': 'Complete your genuinely assigned ghost tasks to pursue the Haunter reveal objective. Respect observed role loss; do not infer hidden warned players or reveal targets.',
    'Phantasm': 'Complete your genuinely assigned ghost tasks to pursue your independent Phantasm win condition. Additional-win versus game-ending behavior depends on settings.',
    'EvilSpirit': 'Help the Spiritcaller toward victory under your assigned Evil Spirit rules. Do not infer the Spiritcaller’s identity or claim an available input route.',
}


def _dict(value):
    return value if isinstance(value, dict) else {}


def _unknown():
    return {'available': False, 'status': 'own-ghost-objective-unavailable',
            'roleName': '', 'originalRoleName': '', 'ownGhostRole': '',
            'faction': 'unknown', 'addOns': [], 'roleRules': [],
            'originalRoleRules': [], 'originalObjectiveContext': 'unknown',
            'objective': 'Unknown; do not substitute the living role or a crew win condition.',
            'otherPlayersRoles': 'unknown', 'assignedTargets': 'unknown'}


def _fresh(state, now):
    bridge = _dict(state.get('bridge'))
    observed, sequence = bridge.get('stateObservedAtUnixMs'), bridge.get('stateSequence')
    session = bridge.get('stateSession')
    return (isinstance(session, str) and 0 < len(session) <= 128
            and type(sequence) is int and sequence > 0
            and type(observed) is int and -.5 <= now - observed / 1000 <= 2)


def applies(state):
    """Select custom-ghost handling even when its assignment is not yet valid.

Only a dead self in a feature-gated snapshot qualifies. Own addon names are
used solely to fail closed on pending/ambiguous identity, never as an objective
or capability fallback. Ordinary dead players retain their existing handling.
"""
    if not isinstance(state, dict) or _dict(state.get('self')).get('alive') is not False:
        return False
    from bridge_compatibility import FEATURE_RELEASES
    bridge = _dict(state.get('bridge'))
    if (not isinstance(bridge.get('version'), str)
            or bridge['version'] not in FEATURE_RELEASES.get('ghost_protect_input', ())
            or type(bridge.get('ghostProtectInputGuardVersion')) is not int
            or bridge['ghostProtectInputGuardVersion'] != 1):
        return False
    own = _dict(state.get('ghostProtectActions'))
    # A present, explicitly unknown native identity is not known absence.
    if own.get('identityKnown') is False:
        return True
    addons = _dict(state.get('role')).get('subRoles')
    return (isinstance(own.get('assignedGhostRole'), str) and own['assignedGhostRole'] in OBJECTIVES
            or isinstance(addons, list) and any(isinstance(x, str) and x in OBJECTIVES for x in addons))


def local_objective(state, validated_assignment=None, *, now=None):
    """Project current validated identity; optional assignment must match this state.

No social_reasoning import: the assignment helper is imported lazily to keep this
projection independent of social strategy. Ability readiness is intentionally not
required: an objective remains meaningful in meetings or during cooldown.
"""
    unknown = _unknown()
    if not own_objective_policy.source_pin_valid():return unknown
    if not isinstance(state, dict) or not _fresh(state, time.time() if now is None else now):
        return unknown
    # Fail closed if the integration helper/feature gate is not installed yet.
    try:
        from ghost_protect_skill import assignment
        own = assignment(state)
    except (ImportError, KeyError, TypeError, ValueError):
        return unknown
    if own is None or own.get('identityKnown') is not True:
        return unknown
    identity = ('assignedGhostRole', 'assignmentToken', 'roundToken', 'localPlayerId',
                'assignmentAvailable', 'identityKnown', 'ownDead', 'ownerType')
    if validated_assignment is not None and (not isinstance(validated_assignment, dict)
            or any(validated_assignment.get(k) != own.get(k) for k in identity)):
        return unknown
    name = own.get('assignedGhostRole')
    if name not in OBJECTIVES:
        return unknown
    role, player = _dict(state.get('role')), _dict(state.get('self'))
    # Existing self metadata is contextual only, but contradictory own identity
    # or multiple/duplicate ghost addons is not a coherent assignment snapshot.
    if 'localPlayerId' in role and (type(role['localPlayerId']) is not int
                                  or role['localPlayerId'] != player.get('id')):
        return unknown
    addons = role.get('subRoles')
    if addons is not None:
        if not isinstance(addons, list) or len(addons) > 32 or any(not isinstance(x, str) for x in addons):
            return unknown
        ghosts = [x for x in addons if x in OBJECTIVES]
        if len(ghosts) > 1 or (ghosts and ghosts != [name]):
            return unknown
    rules = role_encyclopedia.entries_for_roles([name], limit=1)
    if not rules:
        return unknown
    original = role.get('roleName')
    original = original if (role.get('available') is True and isinstance(original, str)
                            and 0 < len(original) <= 80 and original not in OBJECTIVES
                            and original.casefold() not in {'unknown', 'none', 'unavailable', 'unknownrole'}) else ''
    original_metadata = dict(role, subRoles=[x for x in addons if x != name] if isinstance(addons,list) else None)
    original_objective = own_objective_policy.compose(original_metadata)
    original_rules = original_objective.get('roleRules', [])
    composition = ghost_role_policy.composition(name, original_metadata, original_objective)
    mode, effective = composition['mode'], composition['faction']
    original_context = composition['context']
    ghost_bundle = own_objective_policy.rule_bundle([name])
    return {'available': True, 'objectiveResolved': composition['resolved'], 'status': 'own-assigned-ghost-objective',
            'roleName': name, 'originalRoleName': original, 'ownGhostRole': name,
            'faction': effective, 'baseFaction': role.get('faction') if original else 'unknown',
            'addOns': list(addons or []), **ghost_bundle,
            'originalRoleRules': original_rules, 'originalObjective': original_objective,
            'originalObjectiveContext': original_context,
            'compositionMode': mode, 'compositionEvidence': composition['evidence'],
            'compositionScope': composition['scope'], 'settingsStatus': composition['settingsStatus'],
            'components': [*original_objective.get('components', []),
                {'kind': 'assigned-ghost', 'roleName': name, 'mode': mode,
                 'objective': OBJECTIVES[name],
                 'source': own_objective_policy.END + ('#L206-L210' if name == 'Shade' else '#L142-L193')}],
            'objectiveResolutionScope': 'own-role-and-reviewed-ghost-guidance-only; not final winners',
            'winnerEligibility': own_objective_policy.addon_evidence.winner_eligibility(),
            'actionPermissions': 'not-granted-by-objective-evidence',
            'strategyStatus': ('source-reviewed-own-objective-guidance' if composition['resolved'] and original_objective.get('strategyStatus') == 'source-reviewed-own-objective-guidance'
                               else 'unresolved-ghost-composition'),
            'taskPolicy': 'ghost-task-epoch-not-implemented', 'forceCriticalRepair': False,
            'preferCrewActions': False,
            'objective': OBJECTIVES[name], 'otherPlayersRoles': 'unknown',
            'assignedTargets': 'unknown',
            'limits': 'Static role descriptions do not prove configured options, assigned targets, hidden progress, current allegiance, available execution or ability success. Ghost assignability teams are not allegiance changes.'}
