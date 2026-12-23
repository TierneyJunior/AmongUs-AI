"""Bounded ghost composition and model-choice guidance at pinned EHR source.

This is not a target selector or winner calculator. Assignment team masks are
never used as allegiance. Only exact own originals listed below gain new
retention evidence; no ordinary-addon matrix is inferred for them.
"""
from __future__ import annotations

import own_objective_policy

REVISION = 'ce23f0d050f617a59507e5bb0fbfff751d4b5134'
SOURCE = f'https://github.com/Gurge44/EndlessHostRoles/blob/{REVISION}/'
CREW = frozenset({'Crewmate', 'CrewmateEHR'})
IMPOSTOR = frozenset({'Impostor', 'ImpostorEHR'})
RETAINED_ORIGINALS = {
    'GA': CREW, 'Warden': CREW, 'MeetingAngel': CREW, 'Haunter': CREW,
    'Minion': IMPOSTOR, 'Bloodmoon': IMPOSTOR,
    'Facilitator': frozenset({'CovenLeader'}),
}
ROLE_BLOBS = {
    'GA': 'fda4ae80f40ef51afb72bb97acb6edc722b27df2',
    'Warden': '8bb228bdd8ec10bd272c0f13e4ce10438b6982e0',
    'Minion': '8307d8aad1ef212d0b057771548fa336b7ad9060',
    'Bloodmoon': '627a7dbf8c63ec18f4ca6a96be9275a5445a9160',
    'MeetingAngel': 'aed1c36665208e71fb6c7a0ccc63b678486b3df4',
    'Facilitator': 'a5098c4f48860979f3ce24b748ce2b4b28486a6f',
    'Shade': '6d504d135a997cc866ac7d7650e40fb0f8f1dec8',
    'Haunter': 'e05004e05e95863fae2283ef2b329136ef7d24b7',
    'Phantasm': '6c90911744edcdacc692d0a40d6f410078976b89',
}


def evidence(name):
    result = [
        {'url': SOURCE + 'Modules/GhostRolesManager.cs#L25-L44',
         'gitBlob': 'a6b97e635c1783cafb235f328f6f7c559f569ea1'},
        {'url': SOURCE + 'Modules/ExtendedPlayerControl.cs#L40-L46',
         'gitBlob': '747ea98a95879c1547166bd3bb9aa92fb496a10d'},
        {'url': SOURCE + 'Patches/CheckGameEndPatch.cs#L142-L193',
         'gitBlob': '912f4cf845bcdb6cffdfb9a3602a6d84c483c0ce'},
    ]
    if name in ROLE_BLOBS:
        result.append({'url': SOURCE + f'Roles/Standard/Ghost/{name}.cs',
                       'gitBlob': ROLE_BLOBS[name]})
    return result


def composition(name, original, objective):
    """Describe a reviewed own objective; validation belongs to the caller."""
    resolved_original = (objective.get('available') is True
                         and objective.get('objectiveResolved') is True)
    original_name, addons = original.get('roleName'), original.get('subRoles')
    mode = 'unresolved'
    if own_objective_policy.REVISION == REVISION and own_objective_policy.source_pin_valid():
        # Preserve the previously reviewed additional/replacement scope.
        if name == 'Shade':
            mode = 'additional'
        elif (name == 'EvilSpirit' and resolved_original and original_name in CREW | IMPOSTOR
              and isinstance(addons, list)
              and all(x in own_objective_policy.GHOST_RETAINING for x in addons)):
            mode = 'replacement'
        elif (name in RETAINED_ORIGINALS and original_name in RETAINED_ORIGINALS[name]
              and resolved_original and addons == []):
            mode = 'retained'
    resolved = mode != 'unresolved' and resolved_original
    faction = ('spiritcaller' if mode == 'replacement' else objective.get('faction', 'unknown')
               if mode in ('additional', 'retained') else 'unknown')
    context = {
        'additional': 'Retain the original composed objective alongside the additional Shade win.',
        'replacement': 'The Evil Spirit win replaces original team allegiance.',
        'retained': 'Retain this exact reviewed original team objective with the assigned ghost ability. '
                    'The ghost assignment does not replace allegiance.',
        'unresolved': 'Original objective retained as context; this ghost/base/modifier interaction is not resolved.',
    }[mode]
    return {'mode': mode, 'resolved': resolved, 'faction': faction, 'context': context,
            'evidence': evidence(name),
            'scope': 'exact own-role guidance; not assignment eligibility, custom-team settings or final winners',
            'settingsStatus': 'not-observed; no option defaults assumed'}


# These guide an explicitly model-selected targetless input. They do not claim
# that the native automatic target is useful, or infer a hidden effect from CD.
PROTECT_GUIDANCE = {
    'GA': {
        'purpose': 'Consider a normal Protect attempt to support your retained crew objective.',
        'effect': 'The custom protection list can gain a temporary entry for the native target.',
        'uncertainty': 'An already protected target need not gain a new entry; native shield feedback does not prove custom protection.',
        'settings': ['BKProtectDuration', 'AbilityCooldown'],
    },
    'Warden': {
        'purpose': 'Consider temporary speed support for your retained crew objective.',
        'effect': 'The role can raise the native target speed temporarily.',
        'uncertainty': 'A zero or too-small configured increase, or an existing speed entry, can produce no role effect. Recipient notification is optional.',
        'settings': ['WardenAdditionalSpeed', 'ExpressSpeedDur', 'WardenNotifyTarget', 'AbilityCooldown'],
    },
    'Minion': {
        'purpose': 'Consider a blinding attempt for your retained impostor objective.',
        'effect': 'The role can temporarily blind the native target.',
        'uncertainty': 'The callback does not filter allies by team. Do not assume automatic selection avoids allies or infer target vision from your cooldown.',
        'settings': ['MinionBlindDuration', 'AbilityCooldown'],
    },
    'Bloodmoon': {
        'purpose': 'Consider delayed elimination for your retained impostor objective.',
        'effect': 'The role can schedule a native target for a later elimination after its own eligibility checks.',
        'uncertainty': 'Protections can prevent the effect. A meeting can trigger pending deaths or clear them depending on configuration. Cooldown length is not a kill or pending-target counter.',
        'settings': ['Bloodmoon.Duration', 'Bloodmoon.DieOnMeetingCall', 'Bloodmoon.CDCIncreasePerUse', 'AbilityCooldown'],
    },
    'MeetingAngel': {
        'purpose': 'Consider preparing vote protection before a meeting for your retained crew objective.',
        'effect': 'The role can store the native target for later vote reduction.',
        'uncertainty': 'Meeting-count limits and configured target-team filters can reject the effect even when the ordinary button cooldown is clear. Do not infer either from a press.',
        'settings': ['MeetingAngel.NumVotesNegated', 'MeetingAngel.NumMeetingsCooldown', 'MeetingAngel.CanProtectOptions'],
    },
    'Facilitator': {
        'purpose': 'Consider helping your retained Coven objective by attempting a Necronomicon grant.',
        'effect': 'Only a native target whose role is CovenBase can receive this role effect.',
        'uncertainty': 'The recipient is unknown; your original CovenLeader role does not identify other Coven members or prove a grant. No global distribution setting is assumed.',
        'settings': ['AbilityCooldown'],
    },
    'Shade': {
        'purpose': 'Consider marking for the additional Shade win alongside your composed original objective.',
        'effect': 'The role can add the native target to its mark set.',
        'uncertainty': 'A repeated target adds no new coverage. The endgame test uses the surviving-player set; neither marks nor that hidden set are available here.',
        'settings': ['AbilityCooldown'],
    },
}


def protect_guidance(objective):
    """Safe prompt projection: static role rules plus own composition status."""
    name = objective.get('ownGhostRole')
    result = {'status': 'unsupported-ghost-input', 'roleName': name,
              'selection': 'explicit-model-choice-only', 'targetSelection': 'unavailable',
              'effectObserved': False, 'configuredValues': 'unknown',
              'winnerEligibility': 'not-established', 'grantsCapabilities': False}
    if name not in PROTECT_GUIDANCE:
        return result
    result.update(PROTECT_GUIDANCE[name])
    result['settings'] = list(PROTECT_GUIDANCE[name]['settings'])
    result['source'] = evidence(name)[-1]
    result['status'] = ('source-reviewed-bounded-composition' if objective.get('available') is True
                        and objective.get('objectiveResolved') is True else 'unresolved-own-composition')
    if result['status'] == 'unresolved-own-composition':
        result['purpose'] = 'Do not select Protect while your full own ghost composition is unresolved.'
    return result
