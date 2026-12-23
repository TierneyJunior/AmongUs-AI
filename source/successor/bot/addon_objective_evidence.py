"""Pinned modifier-level evidence, never a live assignment or capability oracle.

This metadata contains source references and our summaries, not game source bodies.
All reads are local. Callers establish fresh, legitimate own-role scope first.
"""
from __future__ import annotations

import copy
import hashlib
import json
from functools import lru_cache
from pathlib import Path

REVISION = 'ce23f0d050f617a59507e5bb0fbfff751d4b5134'
SOURCE = f'https://github.com/Gurge44/EndlessHostRoles/blob/{REVISION}/'
CATALOG_PATH = Path(__file__).resolve().parent / 'data' / 'addon_objective_evidence.json'
CATALOG_SHA256 = 'b3427afc45c22e8b9f145b41b9976959b090ee81d79daf206edd5f7dbcfa42dd'
ORDINARY = 'retain_objective_candidate'
BASIS = 'retain_objective_basis_change_candidate'
COUNT = 'retain_objective_count_change_candidate'
COMPATIBILITY_SOURCE = SOURCE + 'Modules/CustomRolesHelper.cs#L1911-L2037'


@lru_cache(maxsize=4)
def _load(path=CATALOG_PATH):
    try:
        raw = Path(path).read_bytes()
        if len(raw) > 256000 or hashlib.sha256(raw).hexdigest() != CATALOG_SHA256:
            return None
        data = json.loads(raw)
        if (type(data.get('schema_version')) is not int or data['schema_version'] != 1
                or data.get('revision') != REVISION or len(data.get('entries', [])) != 104):
            return None
        return data
    except (OSError, ValueError, TypeError):
        return None


def catalog():
    """Return a defensive copy; a projection cannot mutate later policy evidence."""
    return copy.deepcopy(_load())


def source_pin_valid():
    return _load() is not None


def retaining_names():
    data = _load()
    return frozenset(e['identifier'] for e in data['entries'] if e['classification'] == ORDINARY) if data else frozenset()


def component(name):
    data = _load()
    entry = next((e for e in data['entries'] if e['identifier'] == name), None) if data else None
    if entry is None:
        return {'kind': 'own-modifier', 'roleName': name, 'mode': 'unresolved',
                'objective': 'No reviewed modifier composition; do not infer an objective from its name.',
                'source': 'unreviewed-composition', 'grantsCapabilities': False}
    classification = entry['classification']
    mode = ('retain' if classification == ORDINARY else
            'basis-change-unresolved' if classification == BASIS else
            'count-change-unresolved' if classification == COUNT else
            'dynamic-assignment-unresolved' if classification.startswith('dynamic_') else
            'conditional-win-unresolved' if classification.startswith('conditional_') else 'unresolved')
    return {'kind': 'own-modifier', 'roleName': name, 'mode': mode,
            'objective': ('Retains the reviewed main-role objective at this modifier level. '
                          'This does not certify combinations, current assignment eligibility or final winners.'
                          if classification == ORDINARY else
                          'Keep this source effect explicit; full own-objective composition remains unresolved.'),
            'reviewClassification': classification,
            'reviewedEffect': entry['reviewed_effect'],
            'tacticalLimits': copy.deepcopy(entry['tactical_or_lifecycle_limits']),
            'source': entry['implementation_source']['url'],
            'implementationPath': entry['implementation_path'],
            'implementationGitBlob': entry['implementation_git_blob'],
            'effectSources': copy.deepcopy(entry.get('effect_sources', [])),
            'evidenceScope': 'static-modifier-effect-only; no current settings or observed outcome',
            'grantsCapabilities': False}


def winner_eligibility():
    return {'resolved': False, 'status': 'not-established-by-own-role-metadata',
            'customTeam': 'unknown; no own custom-team/settings evidence contract',
            'neutralCoWin': 'unknown; option-sensitive shared winners',
            'sources': [SOURCE + 'Patches/CheckGameEndPatch.cs#L318-L335',
                        SOURCE + 'Patches/CheckGameEndPatch.cs#L346-L371'],
            'limit': 'Own-role objective guidance is not proof that this player is a final winner. '
                     'Unknown does not establish that a custom team exists or is absent.'}


def assignment_eligibility(addons):
    return {'status': 'not-certified' if addons else 'not-applicable-no-addons',
            'source': COMPATIBILITY_SOURCE,
            'unknowns': ['preset main-role/addon bans', 'team-eligibility options',
                         'own vanilla basis, vent eligibility and ability-use prerequisites',
                         'unreviewed interactions and dynamic assignment ordering'] if addons else [],
            'limit': 'Assignment checks are separate from objective guidance for already observed own assignments; '
                     'missing settings do not prove absence of a legitimately observed addon.'}

# These are literal, static assignment-check exclusions. They are NOT winner
# predicates: configured AlwaysSpawnTogether and dynamic SetSubRole can bypass
# this helper. Never remove a fresh own assignment because of these diagnostics.
_MAIN_EXCLUSIONS = {
    'AntiTP': ('Transmitter', 'Miner', 'Escapist', 'Tunneler', 'Ninja'),
    'Autopsy': ('Doctor', 'Tracefinder', 'Scientist', 'ScientistEHR', 'Sunnyboy'),
    'Bait': ('Demolitionist', 'GuardianAngelEHR'),
    'Beartrap': ('Demolitionist', 'GuardianAngelEHR'),
    'Torch': ('GuardianAngelEHR', 'Lighter', 'Ignitor', 'Investigator', 'Eclipse', 'Decryptor'),
    'Bewilder': ('GuardianAngelEHR', 'Lighter', 'Ignitor', 'Investigator', 'Eclipse', 'Decryptor'),
    'Sunglasses': ('GuardianAngelEHR', 'Lighter', 'Ignitor', 'Investigator', 'Eclipse', 'Decryptor'),
    'Constricted': ('Mafioso', 'Evolver', 'Berserker'),
    'Reach': ('Mafioso', 'Evolver', 'Berserker'),
    'Disco': ('Chameleon', 'Swooper', 'Wraith', 'Alchemist', 'Doppelganger'),
    'DoubleShot': ('CopyCat',), 'Dynamo': ('Tank', 'Ankylosaurus'),
    'Flash': ('Tank', 'Zombie', 'Swiftclaw', 'Express', 'Swooper', 'Wraith', 'Chameleon', 'Alchemist', 'Ankylosaurus'),
    'Giant': ('RoomRusher', 'Tank', 'Zombie', 'Swiftclaw', 'Express', 'Swooper', 'Wraith', 'Chameleon', 'Alchemist', 'Ankylosaurus'),
    'Fragile': ('Detour',), 'Gravestone': ('SuperStar', 'Innocent'),
    'Guesser': ('EvilGuesser', 'NiceGuesser', 'Doomsayer', 'CopyCat'),
    'Haste': ('Glitch',),
    'Introvert': ('Leery', 'Samurai', 'Arsonist', 'Revolutionist', 'Investigator', 'Scavenger', 'Analyst'),
    'Lucky': ('Guardian', 'Luckey'),
    'Mare': ('Bomber', 'Nuker', 'Trapster', 'Capitalist', 'Inhibitor', 'Saboteur', 'Swift', 'Nemesis', 'Sniper', 'Fireworker', 'Swooper', 'Vampire'),
    'Mimic': ('Nemesis',),
    'Oblivious': ('Altruist', 'Forensic', 'Cleaner', 'Medusa', 'Mortician', 'Medium', 'GuardianAngelEHR', 'Coroner', 'Vulture'),
    'Schizophrenic': ('Dictator',), 'Seer': ('Mortician', 'TimeMaster'),
    'Sleuth': ('NecroGuesser', 'Imitator', 'Forensic'), 'Spurt': ('Ankylosaurus',),
    'Stealer': ('Bomber', 'Nuker', 'Trapster', 'Capitalist', 'Vindicator'),
    'Nimble': ('Oxyman', 'EngineerEHR', 'Mechanic'),
    'Physicist': ('Survivor', 'Tracefinder', 'Doctor'),
    'Finder': ('Survivor',), 'Noisy': ('Survivor',), 'Examiner': ('Survivor',),
}
_IMP_ONLY = frozenset(('Bluetooth', 'Concealer', 'LastImpostor', 'Mare', 'Mimic',
                       'Stealer', 'Taskcounter', 'Tired', 'Underdog', 'Venom'))


def compatibility(role_name, addons):
    """Diagnose source assignment checks without calling game/team helpers."""
    data = _load()
    pairs = data['known_conflicting_pairs_nonexhaustive'] if data else []
    # The audit list is intentionally nonexhaustive. These extra literal guards
    # are reviewed in the same helper (1979 and 1952 respectively).
    pairs = [*pairs, ['Swift', 'Mare'], ['Spurt', 'Swiftclaw']]
    present = set(addons)
    conflicts = [{'kind': 'addon-pair', 'roles': sorted(pair)}
                 for pair in pairs if set(pair) <= present]
    for addon in addons:
        if (role_name in _MAIN_EXCLUSIONS.get(addon, ())
                or role_name in ('GuardianAngelEHR', 'God', 'GM', 'LazyGuy')
                or role_name == 'DoubleAgent' and addon in _IMP_ONLY):
            conflicts.append({'kind': 'main-role-assignment', 'roles': [role_name, addon]})
    if 'Madmate' in present and len(present) > 1:
        conflicts.append({'kind': 'madmate-assignment-gate', 'roles': sorted(present)})
    return {**assignment_eligibility(addons),
            'status': 'source-assignment-check-conflict' if conflicts else ('not-certified' if addons else 'not-applicable-no-addons'),
            'compatibleUnderReviewedChecks': False if conflicts else None,
            'conflicts': conflicts,
            'coverage': 'reviewed static exclusions only; not all option/basis/team conditions',
            'effectOrder': 'unresolved' if conflicts or len(addons) > 1 else 'not-inferred',
            'assignmentBypassSources': [SOURCE + 'Modules/GameState.cs#L207-L350',
                                       SOURCE + 'Patches/OnGameStartedPatch.cs#L827-L855'],
            'limit': 'Reject certification of a generically compatible combination when conflicts are present. '
                     'Do not reject a fresh observed assignment or erase its objective merely for this reason: '
                     'direct/configured assignment can bypass the generic checker. No effect precedence is inferred.'}
