"""Compose ONLY validated own role metadata, never teams/roles of other players.

Runtime scope/freshness is owned by social_reasoning/session_policy. This pure
layer does not call EHR, discover capabilities, or grant any input adapter.
Reviewed effects and deliberately unresolved cases: OWN_OBJECTIVE_POLICY.md.
"""
from __future__ import annotations

import role_encyclopedia
import addon_objective_evidence as addon_evidence
import nimble_policy
import addon_guesser_policy
import physicist_policy
import finder_policy
import sonar_policy
import deadlined_policy

REVISION = 'ce23f0d050f617a59507e5bb0fbfff751d4b5134'
SOURCE = f'https://github.com/Gurge44/EndlessHostRoles/blob/{REVISION}/'
END = SOURCE + 'Patches/CheckGameEndPatch.cs'
HELPER = SOURCE + 'Modules/ExtendedPlayerControl.cs'
# The main-role enum faction is not effective allegiance. These main roles are
# classified as madmates by CustomRolesHelper.IsMadmate (lines 905-913).
MAD_MAIN = {'Hypocrite', 'Crewpostor', 'Convict', 'Renegade', 'Parasite'}
# These are exact source-reviewed identifiers, never substring/name inference.
REPLACEMENTS = {
    'Madmate': ('impostor', 'Assist the impostor win condition; crew task victory is not your win.', END + '#L142-L152'),
    'Bloodlust': ('bloodlust', 'Pursue the Bloodlust neutral-killer win condition while retaining applicable main-role abilities. Do not assume a single kill-button press kills.', HELPER + '#L330-L336'),
    'Charmed': ('cultist', 'Pursue the Cultist team win condition; your original team objective is replaced.', END + '#L160-L165'),
    'Contagious': ('virus', 'Pursue the Virus team win condition; your original team objective is replaced.', END + '#L172-L177'),
    'Undead': ('necromancer', 'Pursue the Necromancer team win condition; your original team objective is replaced.', END + '#L166-L171'),
    'Entranced': ('coven', 'Pursue the Coven win condition under the Entranced conversion rules.', END + '#L154-L159'),
}
# Reviewed ordinary modifier-level effects. This is not an all-combinations,
# settings, winner or action allowlist. Expanded only at the pinned evidence.
RETAINING = addon_evidence.retaining_names()
# Do not silently widen the separately reviewed EvilSpirit interaction scope.
GHOST_RETAINING = frozenset({'Torch', 'Bewilder', 'Bait'})
TASK_OBJECTIVES = {
    'Workaholic': ('Complete your own assigned tasks for your role win; death eligibility depends on settings.', 'Roles/Standard/Neutral/Evil/Workaholic.cs#L72-L91'),
    'Terrorist': ('Complete your own assigned tasks, then pursue the role-specific death win under configured restrictions.', 'Modules/Utils.cs#L1729-L1775'),
    'Hypocrite': ('Complete your own assigned tasks while alive to trigger the impostor win.', 'Roles/Standard/Impostor/Madmate/Hypocrite.cs#L44-L53'),
    'Crewpostor': ('Task completion can kill a nearest eligible player; frequency, allies and protection depend on settings. Do not infer a target or a kill.', 'Roles/Standard/Impostor/Madmate/Crewpostor.cs#L44-L89'),
}
KNOWN_GHOSTS = {'GA','Warden','Minion','Bloodmoon','MeetingAngel','Facilitator','Shade','Haunter','Phantasm','EvilSpirit'}


def unknown(reason='self-objective-unavailable'):
    return {'available': False, 'objectiveResolved':False, 'status': reason, 'roleName': '', 'faction': 'unknown',
            'baseFaction': 'unknown', 'addOns': [], 'roleRules': [], 'components': [],
            'objective': 'Unknown; do not assume a crew win condition.',
            'strategyStatus': 'unresolved', 'unresolvedModifiers': [],
            'taskPolicy': 'unresolved', 'forceCriticalRepair': False,
            'preferCrewActions': False, 'otherPlayersRoles': 'unknown', 'assignedTargets': 'unknown',
            'objectiveResolutionScope': 'own-role-guidance-only',
            'winnerEligibility': addon_evidence.winner_eligibility(),
            'actionPermissions': 'not-granted-by-objective-evidence'}


def source_pin_valid():
    book=role_encyclopedia.load_encyclopedia();source=book.get('source')
    return (type(book.get('version')) is int and book['version']==1 and isinstance(source,dict)
            and source.get('revision')==REVISION and source.get('gitBlob')=='5361e5841df550d2f632234cfd6cfacf0bb0d6e3'
            and source.get('sha256')=='9bbda4cdc8b63c8133b093d42bc433246890fa7b5264b2606581cfa743813e20')


def rule_bundle(names):
    """Bounded own-only descriptions including the late win-condition sentences.

No catalogue-wide generic strategy is presented as an implemented tactic. Every
omitted/missing/truncated rule is enumerated rather than silently dropping addons.
"""
    if not source_pin_valid():
        return {'roleRules':[], 'ruleProjection':{'missing':list(dict.fromkeys(names)), 'truncated':[],
                'sourceStatus':'unverified-source-pin','detailCharacterBudget':16000,'perRoleCharacterLimit':1600}}
    rules, missing, truncated = [], [], []
    remaining = 16000
    for name in dict.fromkeys(names):
        entry = role_encyclopedia.entry_for(name)
        if not entry or not isinstance(entry.get('details') or entry.get('summary'),str) or not (entry.get('details') or entry.get('summary')).strip():
            missing.append(name)
            continue
        detail = role_encyclopedia._compact_text(entry.get('details') or entry.get('summary'), limit=100000)
        allowance = min(1600, remaining)
        partial = len(detail) > allowance
        text = detail[:allowance]
        if partial:
            truncated.append(name)
            text = text + (' [TRUNCATED: do not assume omitted rules are absent.]' if allowance else '')
        remaining -= min(len(detail), allowance)
        rules.append({'roleName': name, 'name': str(entry.get('name') or name), 'category': str(entry.get('category') or 'unknown'),
                      'details': text, 'truncated': partial,
                      'source': SOURCE + 'Resources/Lang/en_US.json',
                      'sourceKey': str(entry.get('sourceKey') or ''),
                      'evidence': 'static-description; not implemented tactics or observed effects'})
    return {'roleRules': rules, 'ruleProjection': {'missing': missing, 'truncated': truncated,
            'detailCharacterBudget': 16000, 'perRoleCharacterLimit': 1600}}


def compose(role):
    if not source_pin_valid():return unknown('unverified-objective-source-pin')
    if not isinstance(role, dict):return unknown()
    name, faction, addons = role.get('roleName'), role.get('faction'), role.get('subRoles')
    if (role.get('available') is not True or not isinstance(name,str) or not 0<len(name)<=80
            or name!=name.strip() or not isinstance(faction,str) or not faction.strip()
            or not isinstance(addons,list) or len(addons)>32
            or any(not isinstance(x,str) or not 0<len(x)<=80 or x!=x.strip() for x in addons)
            or len(set(addons))!=len(addons) or not role_encyclopedia.entry_for(name)):
        return unknown()
    if addons and not addon_evidence.source_pin_valid():return unknown('unverified-addon-evidence-pin')
    entry=role_encyclopedia.entry_for(name)
    if not isinstance(entry.get('details') or entry.get('summary'),str) or not (entry.get('details') or entry.get('summary')).strip():return unknown('missing-main-role-description')
    category=str(entry.get('category') or '').casefold()
    if 'add-on' in category or 'ghost' in category:return unknown('invalid-main-role-category')
    # This layer must not promote an unvalidated ghost assignment into a living
    # role. The dead projection removes its exact validated ghost before compose.
    if name in KNOWN_GHOSTS or any(x in KNOWN_GHOSTS for x in addons):
        return unknown('own-ghost-assignment-required')
    base = faction.casefold()
    base = 'crew' if base in ('crew','crewmate') else base
    if base not in ('crew','impostor','neutral','coven'):return unknown()
    components=[{'kind':'main-role','roleName':name,'mode':'base','objective':
                 'Apply the exact main-role rules; faction alone is not a complete tactic.'}]
    effective = 'impostor' if name in MAD_MAIN else base
    replacements=[x for x in addons if x in REPLACEMENTS]
    # This exact reviewed composition is deliberately NOT added to RETAINING.
    # Nimble on any other main role or with another addon stays unresolved.
    standalone_nimble = nimble_policy.REVISION == REVISION and nimble_policy.standalone(name, addons, base)
    standalone_guesser = addon_guesser_policy.REVISION == REVISION and addon_guesser_policy.standalone(name, addons, base)
    standalone_physicist = physicist_policy.REVISION == REVISION and physicist_policy.standalone(name, addons, base)
    standalone_finder = finder_policy.REVISION == REVISION and finder_policy.standalone(name, addons, base)
    standalone_deadlined = deadlined_policy.REVISION == REVISION and deadlined_policy.standalone(name, addons, base)
    standalone_sonar = sonar_policy.REVISION == REVISION and sonar_policy.standalone(name, addons, base)
    unresolved=[x for x in addons if x not in REPLACEMENTS and x not in RETAINING
                and not (x == 'Nimble' and standalone_nimble) and not (x == 'Guesser' and standalone_guesser)
                and not (x == 'Physicist' and standalone_physicist)
                and not (x == 'Finder' and standalone_finder)
                and not (x == 'Sonar' and standalone_sonar)
                and not (x == 'Deadlined' and standalone_deadlined)]
    unresolved_reasons=['unreviewed-or-nonordinary-modifier'] if unresolved else []
    # Retention evidence was reviewed for unconverted main objectives. It does
    # not establish conversion/basis/count ordering or mixed-team precedence.
    if replacements and len(addons)>len(replacements):
        unresolved=list(dict.fromkeys([*unresolved,*addons]))
        unresolved_reasons.append('replacement-modifier-interaction-unreviewed')
    compatibility=addon_evidence.compatibility(name,addons)
    for missing in rule_bundle(addons)['ruleProjection']['missing']:
        if missing not in unresolved:unresolved.append(missing)
    expected={'crewmate':'crew','crewmates':'crew','impostors':'impostor','neutral':'neutral','neutrals':'neutral','coven':'coven','madmates':'impostor'}.get(category)
    unresolved_main=expected is None or (expected!=effective and name not in MAD_MAIN)
    # No invented ordering for multiple conversions or conversion + Bloodlust.
    # Preserve descriptions for review, but stop role-dependent execution.
    if len(replacements)>1:
        result=unknown('contradictory-own-objectives')
        result.update(roleName=name,baseFaction=faction,addOns=list(addons),unresolvedModifiers=replacements,
                      components=components,assignmentCompatibility=compatibility,
                      unresolvedReasons=['multiple-replacement-precedence-unreviewed'],**rule_bundle([*replacements,name,*addons]))
        return result
    if replacements:
        modifier=replacements[0];effective,objective,source=REPLACEMENTS[modifier]
        components.append({'kind':'own-modifier','roleName':modifier,'mode':'replacement','objective':objective,'source':source})
    else:
        objective={'crew':'Advance your crew win condition, subject to your exact role rules.',
                   'impostor':'Advance your impostor win condition while preserving cover.',
                   'coven':'Advance your Coven win condition under your own known role rules.',
                   'neutral':'Pursue your exact main-role win condition; do not substitute crew or impostor objectives.'}[effective]
    for modifier in addons:
        if modifier in replacements:continue
        components.append(nimble_policy.objective_component() if modifier == 'Nimble' and standalone_nimble
                          else addon_guesser_policy.objective_component() if modifier == 'Guesser' and standalone_guesser
                          else physicist_policy.objective_component() if modifier == 'Physicist' and standalone_physicist
                          else finder_policy.objective_component() if modifier == 'Finder' and standalone_finder
                          else sonar_policy.objective_component() if modifier == 'Sonar' and standalone_sonar
                          else deadlined_policy.objective_component() if modifier == 'Deadlined' and standalone_deadlined
                          else addon_evidence.component(modifier))
    conditional_guidance=[]
    if unresolved_main or unresolved:
        effective='unknown'
        objective='Effective win condition is unknown until the own modifier/classification conflict is resolved. Base faction is descriptive context only; do not assume crew or another team objective.'
        if len(replacements)==1:
            modifier=replacements[0];team,guidance,source=REPLACEMENTS[modifier]
            conditional_guidance=[{'roleName':modifier,'faction':team,'objective':guidance,
                                  'source':source,'scope':'known-own-replacement-component; full modifier intersection unresolved'}]
            objective=f'Known own {modifier} provides conditional guidance: {guidance} Full modifier intersection and winner eligibility remain unresolved; do not restore the base faction objective.'
    resolved=not unresolved and not unresolved_main
    # Ordinary modifiers can alter reporting, movement, first-period actions or
    # survival. Their retained objective is never a forced crew tactic. Actual
    # own tasks remain model choices only, under the independent task guards.
    crew_guidance = effective=='crew' and resolved
    crew = crew_guidance and not addons
    role_task = name in TASK_OBJECTIVES and not replacements and not unresolved and not unresolved_main
    if role_task:
        task_objective,task_source=TASK_OBJECTIVES[name]
        objective += ' '+task_objective
        components.append({'kind':'main-role-task','roleName':name,'mode':'ability-and-objective',
                           'objective':task_objective,'source':SOURCE+task_source})
    return {'available':True,'objectiveResolved':resolved,'status':'composed-own-objective','roleName':name,'baseFaction':faction,
            'faction':effective,'addOns':list(addons),'components':components,
            'objective':objective,'strategyStatus':'source-reviewed-own-objective-guidance' if resolved else 'unresolved-modifier-composition',
            'objectiveResolutionScope':'own-role-guidance-only; not combination eligibility or final winners',
            'winnerEligibility':addon_evidence.winner_eligibility(),
            'conditionalGuidance':conditional_guidance,
            'assignmentCompatibility':compatibility,
            'actionPermissions':'not-granted-by-objective-evidence',
            'unresolvedReasons':unresolved_reasons+(['main-role-classification-conflict'] if unresolved_main else []),
            'unresolvedModifiers':unresolved,'taskPolicy':('crew-task-progress' if crew else 'model-role-task-choice' if not unresolved and not unresolved_main else 'not-established'),
            'taskBenefit':('source-reviewed-main-role-effect' if role_task else 'crew-progress' if crew else 'conditional-crew-progress; own settings and modifier effects remain relevant' if crew_guidance else 'not-established; actual task choice requires model assessment of own rules'),
            'forceCriticalRepair':crew,'preferCrewActions':crew,
            **rule_bundle([*replacements,name,*addons]),
            'otherPlayersRoles':'unknown','assignedTargets':'unknown',
            'limits':'Role-level guidance does not establish final winner eligibility, custom teams, settings, combination effects, targets, hidden roles, input availability, observed effects, or complete tactics.'}


def identity(state):
    """Defence in depth if malformed telemetry changes identity without its token."""
    role=state.get('role') if isinstance(state,dict) else None
    if not isinstance(role,dict):return None
    addons=role.get('subRoles')
    eligible=role.get('localEligible')
    eligibility=('bool',eligible) if type(eligible) is bool else ('invalid',None)
    return (role.get('available'),eligibility,role.get('localPlayerId'),role.get('roleName'),role.get('roleId'),
            role.get('roleClass'),role.get('faction'),role.get('roundContextToken'),
            tuple(addons) if isinstance(addons,list) and all(isinstance(x,str) for x in addons) else None)


def planning_view(objective, shared, choices):
    """Model-only exact static evidence factoring; never recompose observations."""
    from objective_planning_evidence import project
    return project(objective, shared, choices)
