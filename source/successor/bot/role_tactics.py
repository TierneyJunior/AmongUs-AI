"""Bounded, source-reviewed tactics over existing own/public observations.

This layer ranks or removes already admitted goals. It never creates an adapter,
reads another player's identity, supplies a target, or claims an observed effect.
The caller must obtain the objective through session_policy.self_objective.
"""
from __future__ import annotations

import copy

import own_objective_policy
import repair_skill
from task_observation import require_task_receipt

REVISION = 'ce23f0d050f617a59507e5bb0fbfff751d4b5134'
SOURCE = f'https://github.com/Gurge44/EndlessHostRoles/blob/{REVISION}/'
MAIN_ROLES = frozenset({'Workaholic', 'Hypocrite', 'Terrorist', 'Crewpostor', 'Snitch', 'Speedrunner',
                        'Transporter', 'Alchemist', 'Transmitter', 'Guardian', 'Ignitor', 'Autocrat', 'Safeguard', 'Merchant', 'Express'})
STRICT_TASK_ROLES = frozenset({'Snitch', 'Speedrunner', 'Transporter', 'Alchemist', 'Transmitter',
                              'Guardian', 'Ignitor', 'Autocrat', 'Safeguard', 'Merchant', 'Express'})
# CREWPOSTOR STRICT TASK RECEIPT MEMBERSHIP BEGIN
# Keep generic and explicit task choices on the existing original-plan lifecycle.
STRICT_TASK_ROLES = STRICT_TASK_ROLES | frozenset({'Crewpostor'})
# CREWPOSTOR STRICT TASK RECEIPT MEMBERSHIP END
# REVENANT TASK PREPARATION MEMBERSHIP BEGIN
MAIN_ROLES = MAIN_ROLES | frozenset({'Revenant'})
STRICT_TASK_ROLES = STRICT_TASK_ROLES | frozenset({'Revenant'})
# REVENANT TASK PREPARATION MEMBERSHIP END
# MARSHALL OBSERVED LAST TASK MEMBERSHIP BEGIN
MAIN_ROLES = MAIN_ROLES | frozenset({'Marshall'})
STRICT_TASK_ROLES = STRICT_TASK_ROLES | frozenset({'Marshall'})
# MARSHALL OBSERVED LAST TASK MEMBERSHIP END
# TASK RECIPIENT ASSESSMENT MEMBERSHIP BEGIN
MAIN_ROLES = MAIN_ROLES | frozenset({'SpeedBooster', 'Chef'})
STRICT_TASK_ROLES = STRICT_TASK_ROLES | frozenset({'SpeedBooster', 'Chef'})
# TASK RECIPIENT ASSESSMENT MEMBERSHIP END
# ELECTRIC TASK FREEZE ASSESSMENT MEMBERSHIP BEGIN
MAIN_ROLES = MAIN_ROLES | frozenset({'Electric'})
STRICT_TASK_ROLES = STRICT_TASK_ROLES | frozenset({'Electric'})
# ELECTRIC TASK FREEZE ASSESSMENT MEMBERSHIP END
# HELPER REMOTE TASK ASSESSMENT MEMBERSHIP BEGIN
MAIN_ROLES = MAIN_ROLES | frozenset({'Helper'})
STRICT_TASK_ROLES = STRICT_TASK_ROLES | frozenset({'Helper'})
# HELPER REMOTE TASK ASSESSMENT MEMBERSHIP END
# BENEFACTOR FINITE MARK ASSESSMENT MEMBERSHIP BEGIN
MAIN_ROLES = MAIN_ROLES | frozenset({'Benefactor'})
STRICT_TASK_ROLES = STRICT_TASK_ROLES | frozenset({'Benefactor'})
# BENEFACTOR FINITE MARK ASSESSMENT MEMBERSHIP END
ADDONS = frozenset({'Oblivious'})
# References and original summaries only; no upstream implementation is copied.
EVIDENCE = {
    # BENEFACTOR FINITE MARK SOURCE BEGIN
    'Benefactor': {'path': 'Roles/Standard/Crewmate/Support/Benefactor.cs',
                   'blob': 'b60f109a83f580910fc8e69e9acee3c4169a8a96', 'lines': '20-97'},
    # BENEFACTOR FINITE MARK SOURCE END
    # HELPER REMOTE TASK SOURCE BEGIN
    'Helper': {'path': 'Roles/Standard/Crewmate/Support/Helper.cs',
               'blob': '8507f6269ec70bec63f2d408ba60eaad16542c07', 'lines': '14-44'},
    # HELPER REMOTE TASK SOURCE END
    # ELECTRIC TASK FREEZE SOURCE BEGIN
    'Electric': {'path': 'Roles/Standard/Crewmate/Support/Electric.cs',
                 'blob': '7650921a2b1df3cdb73c5b9c38debd3b821a5a41', 'lines': '26-56'},
    # ELECTRIC TASK FREEZE SOURCE END
    # TASK RECIPIENT ASSESSMENT SOURCE BEGIN
    'SpeedBooster': {'path': 'Roles/Standard/Crewmate/Support/SpeedBooster.cs',
                     'blob': '7d300a7e2a992acff9bb91c681e015c98aed08cc', 'lines': '8-35'},
    'Chef': {'path': 'Roles/Standard/Crewmate/Support/Chef.cs',
             'blob': '75d24907b7a03e9545a22a215fd33073192be24c', 'lines': '35-389'},
    # TASK RECIPIENT ASSESSMENT SOURCE END
    # MARSHALL CONDITIONAL DISCLOSURE SOURCE BEGIN
    'Marshall': {'path': 'Roles/Standard/Crewmate/Power/Marshall.cs',
                 'blob': 'c160cccd35af8018b5b7a366062e569e4a028cd8', 'lines': '47-66'},
    # MARSHALL CONDITIONAL DISCLOSURE SOURCE END
    # REVENANT TASK PREPARATION SOURCE BEGIN
    'Revenant': {'path': 'Roles/Standard/Crewmate/Investigate/Revenant.cs',
                 'blob': 'e3efeacdbc79bc626c747569e9d7f6d7967469fb', 'lines': '38-68'},
    # REVENANT TASK PREPARATION SOURCE END
    'Safeguard': {'path': 'Roles/Standard/Crewmate/Miscellaneous/Safeguard.cs',
                  'blob': 'bbb7672a32b93302d64a1cf9b7be8679aaeaeae9', 'lines': '48-67'},
    'Merchant': {'path': 'Roles/Standard/Crewmate/Support/Merchant.cs',
                 'blob': '8a63c35fbde0870420f12fc6b18be4d9f7c628cb', 'lines': '105-156'},
    'Express': {'path': 'Roles/Standard/Crewmate/Miscellaneous/Express.cs',
                'blob': '07a054088b6f7d4532d7854cda85d8337eb46503', 'lines': '37-59'},
    'Workaholic': {'path': 'Roles/Standard/Neutral/Evil/Workaholic.cs',
                  'blob': '33ace292e9347908ecc59c83e2e445db8a550564', 'lines': '72-91'},
    'Hypocrite': {'path': 'Roles/Standard/Impostor/Madmate/Hypocrite.cs',
                 'blob': 'be44843faabc4478d5af115918d11239b529f3a9', 'lines': '39-66'},
    'Terrorist': {'path': 'Modules/Utils.cs',
                 'blob': 'b8f5249dc22608ce70b20b184ecf53ba342efec4', 'lines': '1729-1747'},
    'Crewpostor': {'path': 'Roles/Standard/Impostor/Madmate/Crewpostor.cs',
                  'blob': '9b4e5a9b15c5001286656902c6096727ac30e803', 'lines': '44-99'},
    'Oblivious': {'path': 'Patches/PlayerControlPatch.cs',
                 'blob': 'b5a54e2dc1676d4ed68487844eea2d449cc9cb09', 'lines': '1180-1184'},
    'Snitch': {'path': 'Roles/Standard/Crewmate/Investigate/Snitch.cs',
               'blob': 'be73ddcaff49a7e34dea00c7374827714850cc37', 'lines': '137-180'},
    'Speedrunner': {'path': 'Roles/Standard/Crewmate/Power/Speedrunner.cs',
                   'blob': '01aa3b424b871eedac010a08f502fa1c5d01ab33', 'lines': '52-92'},
    'Transporter': {'path': 'Roles/Standard/Crewmate/Support/Transporter.cs',
                    'blob': '4bd29a556f28d6009e4f8d365e286851f05e31b5', 'lines': '96-100'},
    'Alchemist': {'path': 'Roles/Standard/Crewmate/Power/Alchemist.cs',
                  'blob': '0f87330f90905db80c3bc0a8605de8236b9e4be1', 'lines': '118-151'},
    'Transmitter': {'path': 'Roles/Standard/Crewmate/Miscellaneous/Transmitter.cs',
                    'blob': 'c025600d89eec6dcf42594c28cb041d4ca6584fd', 'lines': '24-27'},
    'Guardian': {'path': 'Roles/Standard/Crewmate/Power/Guardian.cs',
                 'blob': '5d5d800ef7ff9df1b58880c8b2c8485fc18c7413', 'lines': '18-21'},
    'Ignitor': {'path': 'Roles/Standard/Crewmate/Investigate/Ignitor.cs',
                'blob': '2492dc2299b1fdb47e739a33fdf1c667c696e34e', 'lines': '71-116'},
    'Autocrat': {'path': 'Roles/Standard/Crewmate/Support/Autocrat.cs',
                 'blob': '9dfebd17b5ba900cc6f89cc0cf6678c1f5bdb5e4', 'lines': '23-28'},
}

# Static interpretation only, also for a mentioned role or a composed own role.
# These summaries must not promote an unsupported composition into a tactic.
TASK_EFFECT_GUIDANCE = {
    # BENEFACTOR CONDITIONAL TASK GUIDANCE BEGIN
    'Benefactor': (
        'Benefactor source, when an own completion finds at least one native '
        'ability use, requests a debit before storing the native task.Index. '
        'A later non-Benefactor completion matching that private index can '
        'consume the mark and request a temporary shield. Starting defaults '
        'of three marks and ten seconds are not current budget or duration '
        'receipts. Native/UI task-index correspondence, recipient, successful '
        'debit, mark and protection are unobserved. The special CompleteTask '
        'postfix is alive-gated after its meeting check and before UpdateTask, '
        'not the generic host/HasTasks role hook. UI input or ACK proves none '
        'of that dispatch. Meeting cleanup clears marks/shields in this body '
        'without replenishing uses there; do not infer a current reset/refill.'),
    # BENEFACTOR CONDITIONAL TASK GUIDANCE END
    # HELPER CONDITIONAL TASK GUIDANCE BEGIN
    'Helper': (
        'Helper task-hook source selects a random other Team.Crewmate with native '
        'unfinished tasks and HasTasks, without an alive-recipient filter, then '
        'requests completion of a random incomplete native task for that player. '
        'The living actor is not excluded by the after-death option; its source '
        'default true is not current configuration or bot ghost-task permission. '
        'Eligible population, recipient, remote task and successful completion '
        'are unobserved. Do not select a remote target, reconstruct native counters '
        'or assume a beneficial follow-on role effect or recursive task cascade. '
        'Native task dispatch is host/HasTasks-gated; UI input, ACK or a completed '
        'local list proves neither hook invocation nor remote completion.'),
    # HELPER CONDITIONAL TASK GUIDANCE END
    # ELECTRIC CONDITIONAL TASK GUIDANCE BEGIN
    'Electric': (
        'Electric task-hook source, if invoked with a non-null actor and an eligible '
        'recipient, randomly chooses a living non-Crewmate, not only a killer. It '
        "captures that player's stored speed, assigns minimum speed and schedules "
        'restoration of the captured value. This body does not check whether later '
        'speed updates made that saved value obsolete; overlapping effects could '
        'overwrite newer state, but actual recipient, overlap, current speed and '
        'applied movement are unobserved. Configured duration has source default '
        '3 seconds and range 0.5 to 90 seconds; current configuration and callback '
        'timing are unknown. Do not infer enemy identity, an active freeze, safe '
        'movement or a task-wait interval. Native task dispatch is host/HasTasks-gated; '
        'UI input, ACK or a completed local list proves neither hook invocation nor '
        'a successful freeze or restoration.'),
    # ELECTRIC CONDITIONAL TASK GUIDANCE END
    # TASK RECIPIENT CONDITIONAL GUIDANCE BEGIN
    'SpeedBooster': (
        'SpeedBooster task-hook source, while its actor is alive and the native '
        'pre-increment task-count condition holds, chooses a random living player '
        "without a team filter and adds 0.5 to that player's stored speed. The "
        'recipient may be self or another player; friendly allegiance is not known. '
        'The greater-than-three check in this body selects notification text, not a '
        'clamp on that assignment; other engine rules and actual movement remain '
        'unobserved. Native task dispatch is host/HasTasks-gated. A UI input, ACK or '
        'local task list proves neither hook invocation, recipient, current speed '
        'nor applied effect. Do not reconstruct speed, predict travel time or '
        'assume a useful friendly boost from task completion.'),
    'Chef': (
        'Chef living task-hook source selects another living player using configured '
        'random or nearest mode. Its native Impostor/neutral-killer/Coven predicate '
        'stores rotten food; the other branch randomly attempts a teleport, speed '
        'event, vision event or shield event. Speed assignment overwrites stored '
        'speed with a configured value, and the separate options hook can apply '
        'configured vision multipliers; both settings permit zero, so neither is '
        'a guaranteed boost. Recipient, mode, branch, current settings, event state '
        'and effects are unobserved; do not infer global nearest selection from '
        'local perception. Its report callback clears stored events and requests '
        'suicide for entries in its private rotten-food map, not proof that a report '
        'invokes it or that anyone currently qualifies. Do not seek or suppress a '
        'report to manipulate these unobserved effects. Native task dispatch is '
        'host/HasTasks-gated; task input, ACK or a completed local list proves no '
        'callback, teleport, protection, speed, vision or death outcome.'),
    # TASK RECIPIENT CONDITIONAL GUIDANCE END
    # MARSHALL CONDITIONAL DISCLOSURE GUIDANCE BEGIN
    'Marshall': (
        'Marshall warning-mark source returns a star only for a registered living target '
        'whose native task-finished predicate holds and an eligible seer. Ordinary crew '
        'are eligible; other listed teams depend on configured visibility options. This '
        'can support crew recognition and can disclose the role to additional teams, '
        'but current settings, recipients, helper invocation and rendered marks are '
        'unobserved. The local task-list count is not that native predicate or a matched '
        'disclosure threshold. Assess the last observed task deliberately without '
        'describing earlier tasks as exposure-free. Neither a completed task list nor '
        'the role alone proves a reveal, guess protection, safety or a known ally.'),
    # MARSHALL CONDITIONAL DISCLOSURE GUIDANCE END
    # REVENANT CONDITIONAL REPORT GUIDANCE BEGIN
    'Revenant': (
        'Revenant report-callback source first resets its revival flag, then conditionally '
        'exiles and marks its own living player dead when the native all-tasks-completed '
        'predicate is false. This describes that callback, not proof it ran for a report '
        'or that every meeting causes death. When its private revival flag is set, the '
        'after-meeting hook schedules a delayed attempt to revive and relocate the player '
        'to a random vent; game-end, task-phase, exile-controller and AntiBlackout gates '
        'can skip that attempt. A local completed task list proves neither the native '
        'predicate, survival, revival nor a safe destination. Do not assume permanent or '
        'temporary death from role alone, seek or suppress a report to manipulate that conditional '
        'death, or infer dead-player information access. Existing own lifecycle and action observations remain required.'),
    # REVENANT CONDITIONAL REPORT GUIDANCE END
    'Safeguard': (
        'Safeguard living task completion conditionally starts or extends a temporary timer '
        'when the native completed-task threshold is met. The assignment does not dispose an older '
        'timer, whose callback can later clear the current timer field. Its murder-as-target check rejects '
        'that checked attempt while that timer exists. The threshold, native counters, timer, '
        'remaining duration and protection are unobserved. A local task list or completed '
        'input proves neither shield activation nor duration. This is not general immunity; '
        'never approach danger on assumed protection or time a movement from configured defaults.'),
    'Merchant': (
        'Merchant living task completion can transfer a random eligible addon to a random '
        'eligible other living player, subject to source options, stock and a sales limit. '
        'The addon can be helpful or harmful and may benefit opponents or hurt crew. Recipient, '
        'allegiance, addon selection, stock, sales and current money are unobserved. A task '
        'does not prove a sale, bribe funds or protection. Native bribery also depends on '
        'earlier spending and killer-specific checks; no task-count money reconstruction is valid.'),
    'Express': (
        'Express task completion sets a configured speed when its timer is absent, otherwise '
        'disposes that timer, then starts a new timer whose expiry/cancellation restores the '
        'base game speed. The configured speed can be lower than base speed and duration can '
        'be zero, but the timer constructor rejects nonpositive durations after the speed/timer '
        'mutation. Disposing a timer stops it without running its callbacks. No successful '
        'refresh or later speed restoration is guaranteed. '
        'Current speed, timer, configured values and effect are unobserved. Do not assume '
        'a boost, calculate arrival times, or plan a timed escape from a task acknowledgement.'),
    'Guardian': (
        'Guardian has a conditional native target-murder check that rejects that checked '
        'attempt when its native all-tasks-completed predicate holds. An observed own task '
        'list does not prove the predicate, check invocation or current protection. This '
        'does not establish immunity to every attack, interception or meeting action. '
        'Other native paths and modifiers remain authoritative; do not approach danger '
        'on an assumed successful defense.'),
    'Ignitor': (
        'Ignitor task completion either resets its configured vision-decay timer or selects '
        'configured finished-task vision according to native counters. Finished-task vision '
        'can be lower than starting vision; a task is not a guaranteed vision improvement. '
        'Current timer, native counters and branch, actual vision, configured values and '
        'meeting-time decay behavior are unobserved. Do not infer them from task counts, '
        'a successful input or handbook defaults. Ordinary crew task progress remains '
        'subject to the composed own objective and current admitted choices.'),
    'Autocrat': (
        'Autocrat living task completion conditionally attempts to bring a nearest eligible '
        'living non-venting other player to the local player, with self fallback if none '
        'is found. That global recipient and any arrival are unobserved. Empty local '
        'perception cannot establish self fallback, and a nearby visible player does not '
        'prove global nearest eligibility. No friendly gathering, chosen recipient or '
        'successful relocation is established by ordinary task completion.'),
}


def _dict(value):
    return value if isinstance(value, dict) else {}


def _source(name):
    item = EVIDENCE[name]
    first, last = item['lines'].split('-')
    return {'url': SOURCE + item['path'] + f'#L{first}-L{last}', 'gitBlob': item['blob']}


def qualify_guidance(state, role_context, objective):
    """Replace misleading handbook shorthand only in the final chooser copy.

    This static interpretation applies to active and mentioned entries, including
    unresolved compositions. It neither changes the composed objective nor grants
    any of the plain living-role tactics. Original catalogs and inputs stay intact.
    """
    if (own_objective_policy.REVISION != REVISION or not own_objective_policy.source_pin_valid()
            or not isinstance(role_context, dict) or not isinstance(objective, dict)):
        return role_context, objective
    role_context, objective = copy.deepcopy(role_context), copy.deepcopy(objective)
    encyclopedia = _dict(_dict(role_context.get('role')).get('encyclopedia'))
    boundary = (' This base-role interpretation never overrides the composed own objective '
                'or resolves modifier ordering. It grants no action, target or observed effect.')
    for group in ('activeEntries', 'mentionedEntries'):
        entries = encyclopedia.get(group)
        for entry in entries if isinstance(entries, list) else ():
            if not isinstance(entry, dict):
                continue
            name = entry.get('name')
            # The pinned catalog uses this display alias; this grants no role identity.
            if name == 'Speed Booster':name = 'SpeedBooster'
            if name not in TASK_EFFECT_GUIDANCE:
                continue
            text = TASK_EFFECT_GUIDANCE[name] + boundary
            source = _source(name)
            entry.update(summary=text, details=text, abilities=[], limits=[boundary.strip()],
                         strategy=text, source=source['url'], gitBlob=source['gitBlob'],
                         evidence='conditional-source-interpretation; not a translation quote')
            entry.pop('sourceKey', None)
    rules = objective.get('roleRules')
    for rule in rules if isinstance(rules, list) else ():
        if not isinstance(rule, dict) or rule.get('roleName') not in TASK_EFFECT_GUIDANCE:
            continue
        name = rule['roleName']
        source = _source(name)
        rule.update(details=TASK_EFFECT_GUIDANCE[name] + boundary, source=source['url'],
                    gitBlob=source['gitBlob'],
                    evidence='conditional-source-interpretation; not a translation quote')
        rule.pop('sourceKey', None)
    return role_context, objective


def _task_facts(state, plans, *, strict_receipts=False):
    """Only current assigned own tasks, never world memory or inferred counters.

    An empty list cannot prove all assigned tasks have been completed. We also
    cannot turn a raw incomplete task into an executable plan.
    """
    unknown = {'status': 'unknown', 'remaining': None, 'total': None,
               'executablePlan': False, 'winObserved': False}
    bridge = _dict(state.get('bridge'))
    if type(bridge.get('taskTelemetryVersion')) is not int or bridge['taskTelemetryVersion'] != 1:
        return unknown
    items = _dict(state.get('tasks')).get('items')
    if not isinstance(items, list) or not 0 < len(items) <= 256:
        return unknown
    identities = set()
    instances = set()
    for item in items:
        if (not isinstance(item, dict) or type(item.get('index')) is not int
                or item['index'] < 0 or type(item.get('instanceId')) is not int
                or type(item.get('complete')) is not bool or item['index'] in identities):
            return unknown
        if strict_receipts:
            try:
                require_task_receipt(item, item)
            except RuntimeError:
                return unknown
            if item['instanceId'] in instances:
                return unknown
            instances.add(item['instanceId'])
        identities.add(item['index'])
    remaining = [item for item in items if item['complete'] is False]
    keys = {(item['index'], item['instanceId'], item.get('taskType'), item.get('step'))
            for item in remaining if isinstance(item.get('taskType'), str)
            and type(item.get('step')) is int}
    executable = False
    # Session launches plans[0], not whichever candidate happened to match.
    # Preserve historical units; the new roles require that exact next plan.
    candidates = plans[:1] if strict_receipts else plans
    for plan in candidates:
        task = getattr(plan, 'task', None)
        if (isinstance(task, dict) and type(task.get('index')) is int
                and type(task.get('instanceId')) is int and type(task.get('step')) is int
                and isinstance(task.get('taskType'), str) and task.get('complete') is False
                and (task['index'], task['instanceId'], task['taskType'], task['step']) in keys):
            executable = True
            break
    return {'status': 'incomplete' if remaining else 'observed-list-complete',
            'remaining': len(remaining), 'total': len(items),
            'executablePlan': executable, 'winObserved': False}


def evaluate(state, objective, choices, plans=()):
    """Return explicit tactical branches, their bounds, and executable preferences.

    Preferences apply to model-enabled chooser failure and guarded-role bootstrap;
    disabled-model sessions retain their existing admission and fallback policy.
    All preferences are a subset of choices and an exact current task plan is
    required before preferring task execution.
    """
    result = {'version': 1, 'sourceRevision': REVISION, 'status': 'unsupported-role',
              'implementedUnits': [], 'preferredGoals': [], 'blockedGoals': [], 'removedCandidateGoals': [],
              'decisions': [], 'gaps': [], 'grantsCapabilities': False,
            'scope': 'fifteen plain living main roles and one standalone addon; partial tactics only',
              'fallbackScope': 'model-enabled chooser failure and guarded-role bootstrap; normal guards still apply'}
    if not isinstance(state, dict) or not isinstance(objective, dict):
        result['status'] = 'invalid-own-objective'
        return result
    # Re-expire at the actual chooser boundary, including delayed model calls.
    from session_state import fresh
    try:
        fresh(state)
    except (RuntimeError, ValueError, TypeError, AttributeError):
        result['status'] = 'stale-or-invalid-snapshot'
        return result
    if (own_objective_policy.REVISION != REVISION or not own_objective_policy.source_pin_valid()
            or objective.get('available') is not True):
        result['status'] = 'unverified-own-objective'
        return result
    if objective.get('ownGhostRole'):
        result['status'] = 'unsupported-ghost-tactics'
        result['gaps'] = ['Ghost task reset/list epoch and role-specific recipient/progress evidence are unavailable. '
                          'Living task lists and original-role tactics are not reused.']
        return result
    player, game, role = (_dict(state.get(key)) for key in ('self', 'game', 'role'))
    if (player.get('alive') is not True or game.get('started') is not True
            or game.get('meeting') is not False):
        result['status'] = 'outside-living-gameplay'
        return result
    name, addons = objective.get('roleName'), objective.get('addOns')
    # Task-only compatibility does not promote unresolved Loyal objectives.
    import loyal_task_compatibility
    if (name==role.get('roleName') and addons==role.get('subRoles')
            and loyal_task_compatibility.observation(state) is not None):
        result.update(status='exact-loyal-task-compatibility', guardedTaskFallback=True,
            newTaskRequiresModel=True, preferredGoals=['observe'] if 'observe' in choices else [])
        result['implementedUnits']=['loyal-original-model-task-choice']
        result['gaps']=['Only ordinary task compatibility. Original model choice and task installation/panel permission remain mandatory; no automatic task start, forced repair priority, conversion prediction or winner inference.']
        return result
    import tiebreaker_task_compatibility
    if (name==role.get('roleName') and addons==role.get('subRoles')
            and tiebreaker_task_compatibility.observation(state) is not None):
        result.update(status='exact-tiebreaker-task-compatibility', guardedTaskFallback=True,
            newTaskRequiresModel=True, preferredGoals=['observe'] if 'observe' in choices else [])
        result['implementedUnits']=['tiebreaker-original-model-task-choice']
        result['scope']='Exact current singleton Tiebreaker on living plain Crew; ordinary tasks only'
        result['gaps']=['Only ordinary task compatibility. Original model choice and installed task/panel permission remain mandatory; no automatic task start, vote strategy or information export.']
        return result
    import anchor_blind_shy_task_compatibility
    bounded = anchor_blind_shy_task_compatibility.observation(state)
    if (name==role.get('roleName') and addons==role.get('subRoles') and bounded is not None):
        result.update(status='exact-anchor-blind-shy-task-compatibility', guardedTaskFallback=True,
            newTaskRequiresModel=True, preferredGoals=['observe'] if 'observe' in choices else [])
        result['implementedUnits']=[bounded['addon'].lower()+'-original-model-task-choice']
        result['scope']='Exact current singleton '+bounded['addon']+' on living plain Crew; ordinary tasks only'
        result['gaps']=['Only ordinary task compatibility. Original model choice and installed task/panel permission remain mandatory; no automatic task start, ghost assignment, arrow or whisper behavior grant.']
        return result
    import banana_man_messenger_necroview_task_compatibility
    banana_messenger_necroview = banana_man_messenger_necroview_task_compatibility.observation(state)
    if (name==role.get('roleName') and addons==role.get('subRoles') and banana_messenger_necroview is not None):
        result.update(status='exact-banana-man-messenger-necroview-task-compatibility', guardedTaskFallback=True,
            newTaskRequiresModel=True, preferredGoals=['observe'] if 'observe' in choices else [])
        result['implementedUnits']=[banana_messenger_necroview['addon'].lower()+'-original-model-task-choice']
        result['scope']='Exact current singleton '+banana_messenger_necroview['addon']+' on living plain Crew; ordinary tasks only'
        result['gaps']=['Only ordinary task compatibility. Original model choice and installed task/panel permission remain mandatory; no automatic task start, cosmetics, guess UI, command sending or other-player information.']
        return result
    import registered_crew_task_compatibility
    registered = registered_crew_task_compatibility.observation(state)
    if (name==role.get('roleName') and addons==role.get('subRoles') and registered is not None):
        result.update(status='exact-registered-crew-task-compatibility', guardedTaskFallback=True,
            newTaskRequiresModel=True, preferredGoals=['observe'] if 'observe' in choices else [])
        result['implementedUnits']=[registered['addon'].lower()+'-original-model-task-choice']
        result['scope']='Exact explicitly registered singleton '+registered['addon']+' on living plain Crew; ordinary tasks only'
        result['gaps']=['Only ordinary task compatibility. Original model choice and installed task/panel permission remain mandatory; no automatic task start, whisper, name-color, guess or nearby-player behavior grant.']
        return result
    if (name != role.get('roleName') or addons != role.get('subRoles')
            or objective.get('objectiveResolved') is not True):
        result['status'] = 'unresolved-own-composition'
        return result
    if not isinstance(addons, list):
        result['status'] = 'unresolved-own-composition'
        return result
    available = {choice for choice in choices if isinstance(choice, str)}

    def branch(identifier, owner, condition, recommendation, *, blocked=()):
        result['implementedUnits'].append(identifier)
        result['decisions'].append({'unit': identifier, 'condition': condition,
                                    'recommendation': recommendation, 'source': _source(owner)})
        result['blockedGoals'].extend(blocked)
        result['removedCandidateGoals'].extend(goal for goal in blocked if goal in available)

    # Do not extrapolate source effects through replacement/ordinary intersections.
    # A single Oblivious assignment has a direct body-report guard, but this does
    # not predict forced Bait reports, emergency-button use or prior side effects.
    if addons == ['Oblivious'] and not _dict(objective.get('assignmentCompatibility')).get('conflicts'):
        branch('oblivious-voluntary-body-report', 'Oblivious', 'single resolved own Oblivious addon',
               'Do not attempt voluntary body report. Automatic Bait/other-role reports, '
               'emergency buttons and earlier report side effects are separate and unresolved.', blocked=('report',))
        result['status'] = 'partial-tactics'
        result['gaps'].append('Main-role/addon strategic interaction is not implemented; no main-role task preference is inherited.')
        return result
    if addons:
        result['status'] = 'unsupported-composition'
        result['gaps'].append('No reviewed tactical effect ordering for this addon intersection.')
        return result
    if name not in MAIN_ROLES:
        result['gaps'].append('No role-specific tactical unit implemented for this main role.')
        return result
    result['status'] = 'partial-tactics'
    tasks = _task_facts(state, plans, strict_receipts=name in STRICT_TASK_ROLES)
    result['ownTaskProgress'] = tasks
    can_task = ('task' in available and tasks['executablePlan']
                and tasks['status'] == 'incomplete' and player.get('canMove') is True)
    critical = [system for system in ('reactor', 'oxygen') if repair_skill.active(state, system) is True]
    result['publicCriticalSystems'] = critical
    can_repair = ('repair' in available and player.get('canMove') is True
                  and any(target['system'] in critical for target in repair_skill.targets(state)))

    if name == 'Workaholic':
        branch('workaholic-task-race', name, tasks['status'],
               'Prefer an executable assigned task for the independent task win. While tasks remain, '
               'an observed critical alert with an admitted repair takes survival priority; '
               'this is a conservative strategy, not a source-mandated ordering or a known countdown.')
        result['preferredGoals'] = (['repair'] if can_repair and tasks['status'] == 'incomplete' else []) + (['task'] if can_task else [])
        result['gaps'] += ['Death-win setting, custom teams, exact race timing and final winner eligibility remain unknown.']
    elif name == 'Hypocrite':
        branch('hypocrite-alive-task-win', name, tasks['status'],
               'Prefer an executable assigned task while alive for the impostor win objective. '
               'Do not adopt crew critical-repair priority; configured low-task warnings and ally identities are unknown.',
               blocked=('kill',))
        result['preferredGoals'] = ['task'] if can_task else []
        result['gaps'] += ['Notification threshold, known allies and current winner eligibility are not inferred.']
    elif name == 'Terrorist':
        branch('terrorist-task-preparation', name, tasks['status'],
               'Before tasks are complete, prefer their execution; an admitted critical repair preserves time '
               'to finish. After the observed list is complete, task completion alone is not a win: '
               'death eligibility and suicide permission are unresolved. Do not invent a self-kill action.')
        result['preferredGoals'] = (['repair'] if can_repair and tasks['status'] == 'incomplete' else []) + (['task'] if can_task else [])
        result['gaps'] += ['No deliberate-death tactic, configured suicide eligibility, zero-task victory or winner confirmation.']
    elif name == 'Crewpostor':
        branch('crewpostor-task-trigger-risk', name, tasks['status'],
               'An assigned task can trigger a nearest-eligible-player attack, not ordinary crew progress. '
               'Keep task selection with the model; never automatically finish a task during model failure. '
               'Kill frequency, ally eligibility, reflection/protection and target are unknown.',
               blocked=('kill', 'sabotage_lights'))
        # CREWPOSTOR GUARDED TASK ASSESSMENT BEGIN
        # An enabled-model failure/pending choice holds; it does not cancel work
        # already entered. Each accepted task remains one independently guarded worker.
        result['guardedTaskFallback'] = True
        result['newTaskRequiresModel'] = True
        result['taskStage'] = ('post-task-attack-unconfirmed' if tasks['status'] == 'observed-list-complete'
                               else 'task-attack-assessment-required' if tasks['status'] == 'incomplete'
                               else 'task-receipt-unavailable')
        result['roleEffectEvidence'] = {key: 'unobserved' for key in ('attack', 'target', 'frequency', 'outcome')}
        # CREWPOSTOR GUARDED TASK ASSESSMENT END
        result['gaps'] += ['No target inference, attack-count reconstruction, attack success or automatic task-risk assessment.']
    elif name == 'Snitch':
        # The source's configurable exposure point is not a current setting
        # receipt. Even one remaining task cannot tell us if exposure occurred.
        branch('snitch-task-exposure-assessment', name, tasks['status'],
               'Task progress can expose you to eligible opponents before completion; the current '
               'threshold and exposure are unobserved. Keep task execution model-selectable, but '
               'hold new automatic task starts while awaiting inference or after model failure. '
               'Prefer a valid critical repair, otherwise observe. An observed complete list does '
               'not establish revealed targets; no target-following stage is implemented.')
        result['guardedTaskFallback'] = True
        result['newTaskRequiresModel'] = True
        result['taskStage'] = ('post-task-reveal-unavailable' if tasks['status'] == 'observed-list-complete'
                               else 'exposure-assessment-required' if tasks['status'] == 'incomplete'
                               else 'task-receipt-unavailable')
        result['roleEffectEvidence'] = {'exposure': 'unobserved', 'revealedTargets': 'unobserved'}
        result['preferredGoals'] = (['repair'] if can_repair else []) + [goal for goal in ('observe', 'patrol') if goal in available]
        result['gaps'] += ['No configured exposure threshold, target categories, arrow setting, exposure receipt '
                           'or revealed-target observation. Already model-selected work retains its existing guards; '
                           'a later failure does not undo or cancel it. Explicitly model-disabled policy is unchanged.']
    elif name == 'Speedrunner':
        branch('speedrunner-alive-task-race', name, tasks['status'],
               'Prefer an exact executable own task toward the alive completion trigger that attempts '
               'a crew win. Preserve admitted critical-repair priority to keep that opportunity alive; '
               'this conservative ordering is not a known race countdown. Without an exact current '
               'plan, hold new automatic task starts. An observed complete list is local progress, '
               'not confirmation that the native task-total change or delayed winner attempt occurred.')
        result['guardedTaskFallback'] = True
        result['taskStage'] = ('post-task-outcome-unconfirmed' if tasks['status'] == 'observed-list-complete'
                               else 'alive-task-race' if tasks['status'] == 'incomplete'
                               else 'task-receipt-unavailable')
        result['roleEffectEvidence'] = {'nativeTaskTotalChange': 'unobserved', 'winner': 'unobserved'}
        result['preferredGoals'] = ((['repair'] if can_repair else []) + (['task'] if can_task else [])
                                    + [goal for goal in ('observe', 'patrol') if goal in available])
        result['gaps'] += ['Warning enablement and threshold, configured speed, task overrides, custom-team '
                           'precedence and winner eligibility remain unknown. The source warning checks completed '
                           'tasks despite its option name; no remaining-task warning threshold is inferred. '
                           'Explicitly model-disabled policy is unchanged.']
    elif name == 'Transporter':
        branch('transporter-task-basis-preparation', name, tasks['status'],
               'Prefer an exact executable own task toward the task-completion role-basis change. '
               'An admitted critical repair takes conservative survival priority. A complete observed '
               'list does not prove the basis changed or authorize a shapeshift menu, target, swap '
               'or ability use. Without the exact next plan, hold new automatic task starts.')
        result['guardedTaskFallback'] = True
        result['taskStage'] = ('post-task-basis-unconfirmed' if tasks['status'] == 'observed-list-complete'
                               else 'task-basis-preparation' if tasks['status'] == 'incomplete'
                               else 'task-receipt-unavailable')
        result['roleEffectEvidence'] = {'nativeBasisChange': 'unobserved', 'swapAvailability': 'unobserved'}
        result['preferredGoals'] = ((['repair'] if can_repair else []) + (['task'] if can_task else [])
                                    + [goal for goal in ('observe', 'patrol') if goal in available])
        result['gaps'] += ['No task override, native completion count, ability-use balance, selected first '
                           'swap target, valid second target or observed swap. The task callback changes '
                           'basis, not the composed own team objective. No capability is inferred. '
                           'Explicitly model-disabled policy is unchanged.']
    elif name == 'Alchemist':
        import alchemist_resource
        resource = alchemist_resource.prompt(state)
        result['resourceLifecycle'] = resource
        branch('alchemist-task-potion-replacement-assessment', name, tasks['status'],
               'A living task-completion callback replaces the stored potion with a random draw; '
               'the quick-fix draw instead arms a separate repair effect and clears the stored potion. '
               'Only fresh exact own-rendered resource evidence may inform preservation; native inventory remains unobserved. Keep exact task '
               'execution model-selectable, but hold new automatic task starts while awaiting inference '
               'or after failure so an unassessed task cannot silently replace a stored resource. '
               'Prefer admitted critical repair, otherwise observe. Task completion is not potion use.')
        result['guardedTaskFallback'] = True
        result['newTaskRequiresModel'] = True
        result['taskStage'] = ('post-task-potion-unconfirmed' if tasks['status'] == 'observed-list-complete'
                               else 'potion-replacement-assessment-required' if tasks['status'] == 'incomplete'
                               else 'task-receipt-unavailable')
        result['decisions'][-1]['recommendation'] += ' ' + resource['assessment']
        result['roleEffectEvidence'] = {'storedPotion': 'unobserved', 'potionReplacement': 'unobserved',
                                        'pendingQuickFix': 'unobserved'}
        result['preferredGoals'] = (['repair'] if can_repair else []) + [goal for goal in ('observe', 'patrol') if goal in available]
        result['gaps'] += ['No potion identity, inventory history, automatic drinking, pet/vent authority, '
                           'shield, death, teleport, duration or quick-fix success is inferred. '
                           'This conservative hold does not establish that the current potion is valuable '
                           'or that replacement is always undesirable. Already selected work retains its '
                           'normal guards; explicitly model-disabled policy is unchanged.']
    elif name == 'Transmitter':
        branch('transmitter-task-self-teleport-assessment', name, tasks['status'],
               'Task completion attempts to teleport you to a nearest eligible living non-venting '
               'other player, falling back to yourself if none is found. That player and destination '
               'are unobserved; an empty local view does not prove there is no eligible player. '
               'Keep exact task execution model-selectable, but hold new automatic task starts while '
               'awaiting inference or after failure. Prefer admitted critical repair, otherwise observe. '
               'No safe landing, deliberate recipient or teleport success is inferred.')
        result['guardedTaskFallback'] = True
        result['newTaskRequiresModel'] = True
        result['taskStage'] = ('post-task-teleport-unconfirmed' if tasks['status'] == 'observed-list-complete'
                               else 'self-teleport-assessment-required' if tasks['status'] == 'incomplete'
                               else 'task-receipt-unavailable')
        result['roleEffectEvidence'] = {'destination': 'unobserved', 'teleport': 'unobserved'}
        result['preferredGoals'] = (['repair'] if can_repair else []) + [goal for goal in ('observe', 'patrol') if goal in available]
        result['gaps'] += ['No global player search, nearest-player reconstruction, destination prediction '
                           'or teleport input is added. Already selected work retains its normal task '
                           'and movement guards; a later model failure cannot undo an admitted input. '
                           'Explicitly model-disabled policy is unchanged.']
    # REVENANT TASK PREPARATION BRANCH BEGIN
    elif name == 'Revenant':
        result['scope'] = 'Exact plain living Revenant task preparation; partial tactics only'
        branch('revenant-task-meeting-preparation', name, tasks['status'],
               'Prefer an exact executable own task over a noncritical repair toward the '
               'native all-tasks-completed condition used by the report-death callback. '
               'Keep admitted critical repair first and retain admitted report precedence; '
               'do not suppress or seek a report to manipulate that conditional death. '
               'An observed complete list is not a native predicate or meeting-survival '
               'receipt. Revival and random-vent relocation remain conditional and unobserved.')
        result['guardedTaskFallback'] = True
        result['taskStage'] = ('post-task-meeting-status-unconfirmed' if tasks['status'] == 'observed-list-complete'
                               else 'task-meeting-preparation' if tasks['status'] == 'incomplete'
                               else 'task-receipt-unavailable')
        result['roleEffectEvidence'] = {key: 'unobserved' for key in
                                       ('nativeAllTasksCompleted', 'reportCallbackDeath', 'revival', 'relocation')}
        any_repair = ('repair' in available and player.get('canMove') is True
                      and bool(repair_skill.targets(state)))
        result['preferredGoals'] = ((['repair'] if can_repair else [])
                                    + (['report'] if 'report' in available else [])
                                    + (['task'] if can_task else [])
                                    + (['repair'] if any_repair and not can_repair else [])
                                    + [goal for goal in ('investigate_last_seen', 'patrol', 'observe') if goal in available])
        result['gaps'] += ['This is conservative living-task preparation, not meeting-death, '
                           'native task-counter, revival, teleport, dead-chat or winner evidence. '
                           'Existing valid noncritical repair and exploration remain available '
                           'without an exact task. Explicitly model-disabled policy is unchanged.']
    # REVENANT TASK PREPARATION BRANCH END
    # MARSHALL OBSERVED LAST TASK BRANCH BEGIN
    elif name == 'Marshall':
        result['scope'] = 'Exact plain living Marshall observed-last-task assessment; partial tactics only'
        branch('marshall-observed-last-task-assessment', name, tasks['status'],
               'Keep ordinary earlier-observed-task progress, but ask the model before '
               'the last task in the validated own list. This is a conservative '
               'assessment point, not proof of the native disclosure threshold or '
               'that earlier tasks are safe. Preserve admitted critical repair and '
               'report precedence; current visibility settings and any reveal remain unknown.')
        result['guardedTaskFallback'] = True
        result['newTaskRequiresModel'] = (tasks['status'] != 'incomplete' or tasks['remaining'] == 1)
        result['taskStage'] = ('post-list-disclosure-unconfirmed' if tasks['status'] == 'observed-list-complete'
                               else 'last-observed-task-assessment' if tasks['remaining'] == 1
                               else 'earlier-observed-task-progress' if tasks['status'] == 'incomplete'
                               else 'task-receipt-unavailable')
        result['roleEffectEvidence'] = {key: 'unobserved' for key in
                                       ('nativeTaskFinished', 'visibilitySettings', 'recipients', 'renderedMark')}
        any_repair = ('repair' in available and player.get('canMove') is True
                      and bool(repair_skill.targets(state)))
        result['preferredGoals'] = ((['repair'] if can_repair else [])
                                    + (['report'] if 'report' in available else [])
                                    + (['repair'] if any_repair and not can_repair else [])
                                    + (['task'] if can_task and not result['newTaskRequiresModel'] else [])
                                    + [goal for goal in ('investigate_last_seen', 'patrol', 'observe') if goal in available])
        result['gaps'] += ['The observed-last heuristic does not observe native counters, '
                           'disclosure, recipients or guess protection. Missing or malformed '
                           'task receipts cannot authorize a task, but admitted repair, report '
                           'and exploration remain available. Accepted selected tasks retain '
                           'their existing one-worker retirement and reassessment hold, including '
                           'earlier tasks. Already entered work is not cancelled by this branch. '
                           'Explicitly model-disabled policy is unchanged.']
    # MARSHALL OBSERVED LAST TASK BRANCH END
    # TASK RECIPIENT ASSESSMENT BRANCH BEGIN
    elif name in ('SpeedBooster', 'Chef'):
        result['scope'] = 'Exact plain living ' + name + ' task-recipient assessment; partial tactics only'
        unit = 'speedbooster-task-recipient-assessment' if name == 'SpeedBooster' else 'chef-task-recipient-assessment'
        consequence = ('The native hook can add speed to a random living player of unknown allegiance. '
                       if name == 'SpeedBooster' else
                       'The native hook can select another player for rotten food or a random teleport/event. ')
        branch(unit, name, tasks['status'], consequence +
               'Require a deliberate model choice before every new exact task; '
               'do not automatically start another during model pending/failure. '
               'Recipients and current effects remain unknown. Preserve independently '
               'admitted critical repair, report, ordinary repair and exploration.')
        result['guardedTaskFallback'] = True
        result['newTaskRequiresModel'] = True
        result['taskStage'] = ('post-task-recipient-effects-unconfirmed' if tasks['status'] == 'observed-list-complete'
                               else 'task-recipient-assessment-required' if tasks['status'] == 'incomplete'
                               else 'task-receipt-unavailable')
        effects = (('recipient', 'currentSpeed', 'speedChange') if name == 'SpeedBooster' else
                   ('recipient', 'targetMode', 'randomBranch', 'configuredValues', 'teleport', 'eventState', 'rottenFood'))
        result['roleEffectEvidence'] = {key: 'unobserved' for key in effects}
        any_repair = ('repair' in available and player.get('canMove') is True
                      and bool(repair_skill.targets(state)))
        result['preferredGoals'] = ((['repair'] if can_repair else [])
                                    + (['report'] if 'report' in available else [])
                                    + (['repair'] if any_repair and not can_repair else [])
                                    + [goal for goal in ('investigate_last_seen', 'patrol', 'observe') if goal in available])
        result['gaps'] += ['This is task-by-task assessment, not recipient selection, friendly '
                           'allegiance, native counter, callback-dispatch or effect evidence. '
                           'Already entered work is not cancelled. Accepted tasks retain '
                           'the existing one-worker receipt retirement and no-substitution guards. '
                           'Explicitly model-disabled policy is unchanged.']
    # TASK RECIPIENT ASSESSMENT BRANCH END
    # ELECTRIC TASK FREEZE ASSESSMENT BRANCH BEGIN
    elif name == 'Electric':
        result['scope'] = 'Exact plain living Electric task-freeze assessment; partial tactics only'
        branch('electric-task-freeze-assessment', name, tasks['status'],
               'The native task hook can assign minimum speed to a random living '
               'non-Crewmate and later restore a captured speed value. Require a '
               'deliberate model choice before every new exact task; do not '
               'automatically start another during model pending/failure. Recipient, '
               'current speed, overlap and effects remain unknown. Preserve '
               'independently admitted critical repair, report, ordinary repair '
               'and exploration; do not invent a timed wait or chosen recipient.')
        result['guardedTaskFallback'] = True
        result['newTaskRequiresModel'] = True
        result['taskStage'] = ('post-task-freeze-effects-unconfirmed' if tasks['status'] == 'observed-list-complete'
                               else 'task-freeze-assessment-required' if tasks['status'] == 'incomplete'
                               else 'task-receipt-unavailable')
        result['roleEffectEvidence'] = {key: 'unobserved' for key in
                                       ('recipient', 'currentSpeed', 'configuredDuration', 'overlap', 'freeze', 'restoration')}
        any_repair = ('repair' in available and player.get('canMove') is True
                      and bool(repair_skill.targets(state)))
        result['preferredGoals'] = ((['repair'] if can_repair else [])
                                    + (['report'] if 'report' in available else [])
                                    + (['repair'] if any_repair and not can_repair else [])
                                    + [goal for goal in ('investigate_last_seen', 'patrol', 'observe') if goal in available])
        result['gaps'] += ['This is task-by-task assessment, not killer identification, '
                           'recipient selection, native callback, speed or timer evidence. '
                           'Model unavailability may defer useful crew task progress. '
                           'Already entered work is not cancelled. Accepted tasks retain '
                           'the existing one-worker receipt retirement and no-substitution guards. '
                           'Explicitly model-disabled policy is unchanged.']
    # ELECTRIC TASK FREEZE ASSESSMENT BRANCH END
    # HELPER REMOTE TASK ASSESSMENT BRANCH BEGIN
    elif name == 'Helper':
        result['scope'] = 'Exact plain living Helper remote-task assessment; partial tactics only'
        branch('helper-remote-task-assessment', name, tasks['status'],
               'The native task hook requests completion of a random unfinished '
               'native task for a random eligible other Team.Crewmate, not '
               'necessarily a living recipient. Require a deliberate model '
               'choice before every new exact own task; do not automatically '
               'start another during model pending/failure. Recipient, remote '
               'task and effects remain unknown. Preserve independently admitted '
               'critical repair, report, ordinary repair and exploration.')
        result['guardedTaskFallback'] = True
        result['newTaskRequiresModel'] = True
        result['taskStage'] = ('post-task-remote-effects-unconfirmed' if tasks['status'] == 'observed-list-complete'
                               else 'remote-task-assessment-required' if tasks['status'] == 'incomplete'
                               else 'task-receipt-unavailable')
        result['roleEffectEvidence'] = {key: 'unobserved' for key in
                                       ('eligiblePopulation', 'recipient', 'remoteTask', 'remoteCompletion', 'followOnEffects')}
        any_repair = ('repair' in available and player.get('canMove') is True
                      and bool(repair_skill.targets(state)))
        result['preferredGoals'] = ((['repair'] if can_repair else [])
                                    + (['report'] if 'report' in available else [])
                                    + (['repair'] if any_repair and not can_repair else [])
                                    + [goal for goal in ('investigate_last_seen', 'patrol', 'observe') if goal in available])
        result['gaps'] += ['This is conservative task-by-task assessment, not remote '
                           'recipient/task selection, native dispatch or effect evidence. '
                           'Model unavailability may defer useful crew task progress. '
                           'Ordinary exploration does not cancel entered task work; '
                           'optional report/repair retain existing preemption and cleanup. '
                           'Accepted tasks retain one-worker receipt retirement and '
                           'no-substitution guards. Explicitly model-disabled policy is unchanged.']
    # HELPER REMOTE TASK ASSESSMENT BRANCH END
    # BENEFACTOR FINITE MARK ASSESSMENT BRANCH BEGIN
    elif name == 'Benefactor':
        result['scope'] = 'Exact plain living Benefactor finite-mark assessment; partial tactics only'
        branch('benefactor-finite-mark-assessment', name, tasks['status'],
               'An own native task completion can request a scarce ability-use '
               'debit before recording a native task index for a later shield. '
               'Require a deliberate model choice before every new exact own '
               'task; do not automatically start another during model pending '
               'or failure. Remaining uses, index correspondence, recipient '
               'and effects remain unknown. Preserve independently admitted '
               'critical repair, report, ordinary repair and exploration.')
        result['guardedTaskFallback'] = True
        result['newTaskRequiresModel'] = True
        result['taskStage'] = ('post-task-mark-effects-unconfirmed' if tasks['status'] == 'observed-list-complete'
                               else 'finite-mark-assessment-required' if tasks['status'] == 'incomplete'
                               else 'task-receipt-unavailable')
        result['roleEffectEvidence'] = {key: 'unobserved' for key in
                                       ('remainingUses', 'nativeTaskIndex', 'mark', 'recipient', 'shield', 'refill')}
        any_repair = ('repair' in available and player.get('canMove') is True
                      and bool(repair_skill.targets(state)))
        result['preferredGoals'] = ((['repair'] if can_repair else [])
                                    + (['report'] if 'report' in available else [])
                                    + (['repair'] if any_repair and not can_repair else [])
                                    + [goal for goal in ('investigate_last_seen', 'patrol', 'observe') if goal in available])
        result['gaps'] += ['This is conservative task-by-task assessment, not optimal '
                           'mark placement, current budget, native dispatch or effect evidence. '
                           'Model unavailability may defer useful crew task progress. '
                           'Ordinary exploration does not cancel entered task work; '
                           'optional report/repair retain existing preemption and cleanup. '
                           'Independent actions do not guarantee preservation of marks or uses. '
                           'Accepted tasks retain one-worker receipt retirement and '
                           'no-substitution guards. Explicitly model-disabled policy is unchanged.']
    # BENEFACTOR FINITE MARK ASSESSMENT BRANCH END
    elif name == 'Guardian':
        branch('guardian-task-defense-preparation', name, tasks['status'],
               'Prefer an exact executable own task toward the native all-tasks-completed predicate '
               'used by the murder-as-target check. An admitted critical repair takes conservative '
               'survival priority; otherwise prefer the task over a noncritical repair. A complete '
               'observed list does not prove that native predicate or present protection, and does '
               'not authorize approaching danger or ignoring another attack path.')
        result['guardedTaskFallback'] = True
        result['taskStage'] = ('post-task-defense-unconfirmed' if tasks['status'] == 'observed-list-complete'
                               else 'task-defense-preparation' if tasks['status'] == 'incomplete'
                               else 'task-receipt-unavailable')
        result['roleEffectEvidence'] = {'nativeAllTasksCompleted': 'unobserved', 'protection': 'unobserved'}
        result['preferredGoals'] = ((['repair'] if can_repair else []) + (['task'] if can_task else [])
                                    + [goal for goal in ('observe', 'patrol') if goal in available])
        result['gaps'] += ['No native task counter, task override, blanket invulnerability, murder-check '
                           'invocation, bypass exclusion or successful defense is inferred. Task preference '
                           'is a conservative preparation strategy, not an observed effect. '
                           'Explicitly model-disabled policy is unchanged.']
    elif name == 'Ignitor':
        branch('ignitor-task-vision-transition-assessment', name, tasks['status'],
               'The task callback either resets the configured decay timer or switches to '
               'finished-task vision according to native counters. Current timer, configured '
               'vision and native callback branch are unknown; finished-task vision can be lower '
               'than starting vision. Keep exact tasks deliberately model-selectable for the '
               'ordinary crew objective, but hold new automatic starts while awaiting inference '
               'or after failure. Prefer admitted critical repair, otherwise observe. This is '
               'not a claim that the next task brightens vision, that lights repair is useless, '
               'or that delaying task completion is always beneficial.')
        result['guardedTaskFallback'] = True
        result['newTaskRequiresModel'] = True
        result['taskStage'] = ('post-task-vision-unconfirmed' if tasks['status'] == 'observed-list-complete'
                               else 'vision-transition-assessment-required' if tasks['status'] == 'incomplete'
                               else 'task-receipt-unavailable')
        result['roleEffectEvidence'] = {'decayTimer': 'unobserved', 'nativeTaskBranch': 'unobserved',
                                        'currentVision': 'unobserved'}
        result['preferredGoals'] = (['repair'] if can_repair else []) + [goal for goal in ('observe', 'patrol') if goal in available]
        result['gaps'] += ['No vision multiplier, timer deadline, meeting-time decay setting, native task '
                           'counter, callback result or guaranteed vision improvement is inferred. '
                           'The source finished-vision value can be lower than starting vision. '
                           'Movement still uses admitted ordinary routes and current controls. '
                           'Already selected work retains normal guards; each returned worker '
                           'requires reassessment under enabled-model policy. '
                           'Explicitly model-disabled policy is unchanged.']
    elif name == 'Autocrat':
        branch('autocrat-task-player-relocation-assessment', name, tasks['status'],
               'A living task-completion callback attempts to bring a nearest eligible living '
               'non-venting other player to you, falling back to yourself if none is found. '
               'The recipient and their eligibility are unobserved; an empty local view does not '
               'prove self fallback, and visible proximity does not identify the global nearest '
               'player. Keep exact tasks deliberately model-selectable, but hold new automatic '
               'task starts while awaiting inference or after failure. Prefer admitted critical '
               'repair, otherwise observe. No player arrival or safe gathering is inferred.')
        result['guardedTaskFallback'] = True
        result['newTaskRequiresModel'] = True
        result['taskStage'] = ('post-task-relocation-unconfirmed' if tasks['status'] == 'observed-list-complete'
                               else 'player-relocation-assessment-required' if tasks['status'] == 'incomplete'
                               else 'task-receipt-unavailable')
        result['roleEffectEvidence'] = {'recipient': 'unobserved', 'relocation': 'unobserved'}
        result['preferredGoals'] = (['repair'] if can_repair else []) + [goal for goal in ('observe', 'patrol') if goal in available]
        result['gaps'] += ['No global player search, hidden recipient identity, chosen gathering target, '
                           'teleport input or role-effect success is added. Already selected work retains '
                           'normal task and movement guards; each returned worker requires reassessment '
                           'under enabled-model policy. Explicitly model-disabled policy is unchanged.']
    elif name == 'Safeguard':
        branch('safeguard-task-shield-preparation', name, tasks['status'],
               'Prefer an exact executable own task toward the conditional temporary defense '
               'threshold, with admitted critical repair first. This is preparation, not a '
               'claim that any task starts or extends protection: native completed count, '
               'threshold and timer are unobserved, and an older timer callback can clear newer protection. '
               'Continue using ordinary guarded movement '
               'without timing a route or approaching danger on an assumed shield.')
        result['guardedTaskFallback'] = True
        result['taskStage'] = ('post-task-shield-unconfirmed' if tasks['status'] == 'observed-list-complete'
                               else 'shield-threshold-preparation' if tasks['status'] == 'incomplete'
                               else 'task-receipt-unavailable')
        result['roleEffectEvidence'] = {'thresholdReached': 'unobserved', 'shield': 'unobserved',
                                       'remainingDuration': 'unobserved'}
        result['preferredGoals'] = ((['repair'] if can_repair else []) + (['task'] if can_task else [])
                                    + [goal for goal in ('observe', 'patrol') if goal in available])
        result['gaps'] += ['No shield activation, extension, duration, bypass immunity or optimal '
                           'task-spacing policy is established. Exact task preparation is not '
                           'a defensive timing controller. Explicitly model-disabled policy is unchanged.']
    elif name == 'Merchant':
        branch('merchant-task-random-addon-assessment', name, tasks['status'],
               'Keep an exact task available for a deliberate model choice, but do not '
               'automatically start or chain tasks during enabled-model bootstrap/failure: '
               'completion can transfer a random helpful or harmful addon to an unobserved '
               'eligible recipient. Unknown settings do not justify assuming crew benefit. '
               'Prefer admitted critical repair, otherwise observe and reassess each task return. '
               'No sale, money balance, bribe or protection is inferred from own progress.')
        result['guardedTaskFallback'] = True
        result['newTaskRequiresModel'] = True
        result['taskStage'] = ('post-task-sale-unconfirmed' if tasks['status'] == 'observed-list-complete'
                               else 'random-addon-transfer-assessment-required' if tasks['status'] == 'incomplete'
                               else 'task-receipt-unavailable')
        result['roleEffectEvidence'] = {'recipient': 'unobserved', 'addon': 'unobserved',
                                       'sale': 'unobserved', 'bribeFunds': 'unobserved'}
        result['preferredGoals'] = (['repair'] if can_repair else []) + [goal for goal in ('observe', 'patrol') if goal in available]
        result['gaps'] += ['No recipient choice, private addon eligibility, sales-limit exhaustion, '
                           'stock, money or bribe success observation. This assessment gate is not '
                           'a claim that delaying crew tasks is always beneficial. Already selected '
                           'work retains normal guards; explicitly model-disabled policy is unchanged.']
    elif name == 'Express':
        branch('express-task-speed-transition-assessment', name, tasks['status'],
               'Keep exact tasks deliberately selectable, but hold new automatic starts during '
               'enabled-model bootstrap/failure and reassess after each task worker returns. '
               'Completion changes native speed/timer state: the configured speed may be lower '
               'than base speed; zero duration throws after speed/timer mutation, and an existing timer '
               'is disposed without invoking its callbacks. '
               'Prefer admitted critical repair, otherwise observe. Do not plan a timed escape, '
               'predict a speed refresh or alter navigation speed from a task acknowledgement.')
        result['guardedTaskFallback'] = True
        result['newTaskRequiresModel'] = True
        result['taskStage'] = ('post-task-speed-unconfirmed' if tasks['status'] == 'observed-list-complete'
                               else 'speed-transition-assessment-required' if tasks['status'] == 'incomplete'
                               else 'task-receipt-unavailable')
        result['roleEffectEvidence'] = {'speed': 'unobserved', 'timer': 'unobserved',
                                       'speedTransition': 'unobserved'}
        result['preferredGoals'] = (['repair'] if can_repair else []) + [goal for goal in ('observe', 'patrol') if goal in available]
        result['gaps'] += ['No native speed value, acceleration guarantee, timer or optimal '
                           'task-spacing policy. Actual guarded navigation remains authoritative. '
                           'Already selected work is not cancelled by inference failure; '
                           'explicitly model-disabled policy is unchanged.']
    # OBSERVED COMPLETE TASK ORDINARY CONTINUATION BEGIN
    if (name in ('Guardian', 'Safeguard', 'Transporter')
            and tasks['status'] == 'observed-list-complete' and player.get('canMove') is True):
        any_repair = ('repair' in available and bool(repair_skill.targets(state)))
        result['preferredGoals'] = ((['repair'] if can_repair else [])
                                    + (['report'] if 'report' in available else [])
                                    + (['repair'] if any_repair and not can_repair else [])
                                    + [goal for goal in ('investigate_last_seen', 'patrol', 'observe') if goal in available])
        result['postTaskContinuation'] = {
            'taskEvidence': 'current-nonempty-strict-own-list-complete',
            'policy': 'Continue independently admitted ordinary crew work instead of an observe-first hold.',
            'limits': 'The list does not prove native task completion, protection, remaining shield time, role-basis change or ability readiness. No danger, safe route, swap or target is inferred. Current action and movement guards remain authoritative; a retired deliberate task retains its pending-model hold until an accepted new result.'}
    # OBSERVED COMPLETE TASK ORDINARY CONTINUATION END
    # TASK RELOCATION ORDINARY WORK CONTINUATION BEGIN
    if name in ('Transmitter', 'Autocrat') and player.get('canMove') is True:
        any_repair = ('repair' in available and bool(repair_skill.targets(state)))
        result['preferredGoals'] = ((['repair'] if can_repair else [])
                                    + (['report'] if 'report' in available else [])
                                    + (['repair'] if any_repair and not can_repair else [])
                                    + [goal for goal in ('investigate_last_seen', 'patrol', 'observe') if goal in available])
        result['decisions'][-1]['recommendation'] = result['decisions'][-1]['recommendation'].replace(
            'Prefer admitted critical repair, otherwise observe.',
            'Prefer valid admitted critical repair, then admitted report and valid ordinary repair, '
            'then ordinary exploration. This policy does not assess or authorize a task input; native collateral effects remain unknown.', 1)
    # TASK RELOCATION ORDINARY WORK CONTINUATION END
    # ALCHEMIST OBSERVED COMPLETE ORDINARY CONTINUATION BEGIN
    if (name == 'Alchemist' and tasks['status'] == 'observed-list-complete'
            and player.get('canMove') is True):
        any_repair = ('repair' in available and bool(repair_skill.targets(state)))
        result['preferredGoals'] = ((['repair'] if can_repair else [])
                                    + (['report'] if 'report' in available else [])
                                    + (['repair'] if any_repair and not can_repair else [])
                                    + [goal for goal in ('investigate_last_seen', 'patrol', 'observe') if goal in available])
        qualification = (
            'After this strictly observed completed list, the preceding resource-display advice is not an idle requirement or permission for another task. '
            'Continue only independently admitted ordinary work. Ordinary actions do not guarantee resource preservation; '
            'admitted repair may consume pending quick-fix, with native effects unconfirmed. '
            'Separate Drink and Invisibility intentions still need their own fresh model choice and route guards.')
        result['decisions'][-1]['recommendation'] = result['decisions'][-1]['recommendation'].replace(
            'Prefer admitted critical repair, otherwise observe.',
            'Prefer valid admitted critical repair, then admitted report and valid ordinary repair, then ordinary exploration.', 1) + ' ' + qualification
        result['resourceLifecycle'] = dict(result['resourceLifecycle'],
            assessment=result['resourceLifecycle']['assessment'] + ' ' + qualification)
    # ALCHEMIST OBSERVED COMPLETE ORDINARY CONTINUATION END
    # MERCHANT TASK ASSESSMENT ORDINARY WORK BEGIN
    if name == 'Merchant' and player.get('canMove') is True:
        any_repair = ('repair' in available and bool(repair_skill.targets(state)))
        result['preferredGoals'] = ((['repair'] if can_repair else [])
                                    + (['report'] if 'report' in available else [])
                                    + (['repair'] if any_repair and not can_repair else [])
                                    + [goal for goal in ('investigate_last_seen', 'patrol', 'observe') if goal in available])
        result['decisions'][-1]['recommendation'] = result['decisions'][-1]['recommendation'].replace(
            'Prefer admitted critical repair, otherwise observe and reassess each task return.',
            'Prefer valid admitted critical repair, then admitted report and valid ordinary repair, '
            'then ordinary exploration; reassess each task return. This ordinary-work policy does not '
            'assess or authorize another task and does not infer sale, stock, bribe funds or protection; '
            'native collateral effects remain unknown.', 1)
    # MERCHANT TASK ASSESSMENT ORDINARY WORK END
    # TASK VISION SPEED ORDINARY WORK CONTINUATION BEGIN
    if name in ('Ignitor', 'Express') and player.get('canMove') is True:
        any_repair = ('repair' in available and bool(repair_skill.targets(state)))
        result['preferredGoals'] = ((['repair'] if can_repair else [])
                                    + (['report'] if 'report' in available else [])
                                    + (['repair'] if any_repair and not can_repair else [])
                                    + [goal for goal in ('investigate_last_seen', 'patrol', 'observe') if goal in available])
        result['decisions'][-1]['recommendation'] = result['decisions'][-1]['recommendation'].replace(
            'Prefer admitted critical repair, otherwise observe.',
            'Prefer valid admitted critical repair, then admitted report and valid ordinary repair, '
            'then ordinary exploration. This policy does not assess or authorize another task. '
            'Current vision, speed, timers and native effects remain unknown; no safe route or timed movement is inferred.', 1)
        if name == 'Express':
            result['gaps'][-1] = result['gaps'][-1].replace(
                'Already selected work is not cancelled by inference failure;',
                'Ordinary exploration fallback does not cancel selected work; independently admitted report or repair may preempt through existing cleanup. A returned selected worker retains its pending-model hold;', 1)
    # TASK VISION SPEED ORDINARY WORK CONTINUATION END
    # SNITCH SPEEDRUNNER COMPLETED LIST ORDINARY WORK BEGIN
    if (name in ('Snitch', 'Speedrunner') and tasks['status'] == 'observed-list-complete'
            and player.get('canMove') is True):
        any_repair = ('repair' in available and bool(repair_skill.targets(state)))
        result['preferredGoals'] = ((['repair'] if can_repair else [])
                                    + (['report'] if 'report' in available else [])
                                    + (['repair'] if any_repair and not can_repair else [])
                                    + [goal for goal in ('investigate_last_seen', 'patrol', 'observe') if goal in available])
        result['postTaskContinuation'] = {
            'taskEvidence': 'current-nonempty-strict-own-list-complete',
            'policy': 'Continue independently admitted ordinary crew work instead of an observe-first hold after this observed list.',
            'limits': 'The list proves neither Snitch exposure, revealed targets or arrows nor Speedrunner native task-total changes, delayed winner attempts or winner state. No target following, safe route or post-end movement permission follows. Current game, action and movement guards remain authoritative; a returned selected task retains its pending-model hold until an accepted new result.'}
        if name == 'Snitch':
            result['decisions'][-1]['recommendation'] = result['decisions'][-1]['recommendation'].replace(
                'Prefer a valid critical repair, otherwise observe.',
                'After this strict completed list, prefer valid admitted critical repair, then admitted report '
                'and valid ordinary repair, then ordinary exploration; this is not permission for another task or target following.', 1)
            result['gaps'][-1] = result['gaps'][-1].replace(
                'a later failure does not undo or cancel it.',
                'ordinary exploration fallback does not cancel it, but independently admitted report or repair '
                'may preempt through existing cleanup; a returned selected worker retains its pending-model hold.', 1)
    # SNITCH SPEEDRUNNER COMPLETED LIST ORDINARY WORK END
    result['gaps'].append('These are bounded tactical units, not complete strategy or live certification.')
    return result


def restrict(choices, tactics):
    """Only subtract; this module cannot manufacture an executable action."""
    blocked = set(tactics.get('blockedGoals', ()))
    return [choice for choice in choices if choice not in blocked]


def fallback(tactics, choices):
    """The first still-admitted reviewed preference, or no override."""
    return next((goal for goal in tactics.get('preferredGoals', ()) if goal in choices), None)


def guarded_fallback(tactics, choices, *, previous=None):
    """A bounded new-role fallback, or None when this guard does not apply.

    A previously established guard may only restrict after freshness/identity
    loss. It cannot preserve the old task or repair preference. Production
    choices always include observe, a no-input goal; missing it fails closed.
    """
    if tactics.get('guardedTaskFallback') is True:
        return fallback(tactics, choices) or 'observe'
    if _dict(previous).get('guardedTaskFallback') is True:
        return 'observe'
    return None


def task_receipt(plan):
    """Copy only the exact own-task identity/stage that this choice assessed."""
    task = getattr(plan, 'task', None)
    try:
        require_task_receipt(task, task)
    except RuntimeError:
        return None
    if task['complete'] is not False:
        return None
    return {key: task[key] for key in ('index', 'instanceId', 'taskType', 'step', 'complete')}


def task_receipt_matches(receipt, plan):
    """Never transfer a generic task goal to a different or progressed plan."""
    if not isinstance(receipt, dict):
        return False
    try:
        require_task_receipt(receipt, receipt)
    except RuntimeError:
        return False
    return receipt == task_receipt(plan)
