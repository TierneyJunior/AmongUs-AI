"""Compile the private Skeld playbook against the pinned per-role contracts.

Everything here ranks goals. Only the current personal view and managed client
can authorize an input. The public panel never receives an actor's strategy.
"""
from __future__ import annotations

from dataclasses import dataclass
from pathlib import Path
import csv
import json

from own_objective_policy import MAD_MAIN, REPLACEMENTS, REVISION
from role_tactics import STRICT_TASK_ROLES, TASK_EFFECT_GUIDANCE

DATA = Path(__file__).resolve().parent / 'data'
STYLES = set('ambush bait collect deliver escort fix frame group guard hunt investigate isolate patrol rush '
             'stealth survive trap travel work'.split())
VERBS = set('act bump call card clean commit cycle double guide hit honk morph note pet protect revert shop stay '
            'strike track vanish vent vitals'.split())
TARGETS = set('ally doused dry friendly last marked partner prey quarry recruit suspect trust unknown'.split())
CONDITIONS = set('accumulated aim armed benefit blocked book budget buff bullets channel charged chase clear close '
                 'complete cooling craft crisis critical cycle danger dark defect designated device disguise doom '
                 'drag earned eligible equipped escape fallback finished firework focus form fresh fresh_vent harm '
                 'harvest hidden hot ignite infected interval item kill_turn lined lone lone_suspect low_risk '
                 'marked mix objective obscured once outnumber pair paired pairmark peace points potion primed '
                 'proven quota rampage recent recipe remote remote_mark renew revealed revive risk room safe '
                 'scene second selected shifted soul spell spent stat stone store supply surplus suspect_vent threat '
                 'traffic trapped tune unseen unselected upgrade urgent warning weapon wipe witnessed'.split())
DEBATES = set('accuse alibi assume audit bloc choose cleanse collect compare compare_pair court cover daybreak '
              'deathnote decree defend designate dictate divert empower erase evidence execute exile exorcise '
              'fabricate forge guess imitate inquire invite jail judge mark math medium necro negotiate note partner '
              'predict prosecute provoke puppet question recruit reflect report retribute reveal revenge select '
              'shortlist silent summon survival swap tax tether trail unmask weighted witness'.split())


@dataclass(frozen=True)
class Clause:
    verb: str
    trigger: str
    subject: str = ''


@dataclass(frozen=True)
class Strategy:
    name: str
    faction: str
    killer: bool
    approach: str
    rules: tuple[Clause, ...]
    meeting: str
    objective: str
    strict_tasks: bool
    task_effect: str


def _rows(filename):
    with (DATA / filename).open(encoding='utf-8-sig', newline='') as data:
        yield from csv.DictReader(data, delimiter='\t')


def _compile():
    contracts = {}
    for file in ('crewmate', 'impostor_coven', 'neutral', 'composed_special'):
        data = json.loads((DATA / 'role_contracts' / (file + '.json')).read_text(encoding='utf-8-sig'))
        if not REVISION.startswith(data['sourcePin']) or len(data['sourcePin']) < 7:
            raise ValueError('Unmatched Classic role data')
        for entry in data['roles']:
            contracts[entry['roleId']] = entry
    roles = {}
    for row in _rows('private_classic.tsv'):
        name = row['role']
        metadata = contracts[name]
        clauses = () if row['rules'] == '-' else tuple(Clause(*s.split('/')) for s in row['rules'].split())
        if (not row['objective'] or name in roles or row['approach'] not in STYLES or row['meeting'] not in DEBATES or
                any(c.verb not in VERBS or c.trigger not in CONDITIONS or c.subject and c.subject not in TARGETS
                    for c in clauses)):
            raise ValueError('Invalid Classic tactic for ' + name)
        faction = metadata['faction'].lower()
        killer = faction in ('impostor', 'coven') or any('/Killing/' in file for file in metadata['sourceFiles'])
        roles[name] = Strategy(name, faction, killer, row['approach'], clauses, row['meeting'], row['objective'],
                               name in STRICT_TASK_ROLES, TASK_EFFECT_GUIDANCE.get(name, ''))
    modifiers = {row['role']: row['effect'] for row in _rows('private_modifiers.tsv')}
    kinds = lambda *groups: {n for n, r in contracts.items() if r['kind'] in groups}
    if (len(roles) != 441 or set(roles) != kinds('main', 'ghost') or len(modifiers) != 112 or
            set(modifiers) != kinds('addon', 'status') or any(not effect for effect in modifiers.values())):
        raise ValueError('Incomplete Classic playbook')
    # Keep the historical contracts and their upstream pin intact. The
    # following two additional capabilities are from the 8.1.2 host.
    # Upstream references and file digests are listed in the build guide.
    roles['Tundra'] = Strategy('Tundra', 'coven', True, 'hunt', (Clause('strike','lone','prey'),),
        'bloc', 'Freeze a lone opponent. Keep allies away from an empowered attack.', False, '')
    roles['Influencer'] = Strategy('Influencer', 'crew', False, 'guard', (Clause('guide','close','trust'),),
        'defend', 'Send an available picture to a living player through Spirit Guide.', False, '')
    return roles, modifiers, kinds('ghost') | {'Influencer'}


ROLES, MODIFIERS, GHOSTS = _compile()
ANTI_CREW = {'Auditor', 'Curser', 'Magistrate', 'Seamstress', 'Spirit', 'Starspawn'}
TASK_WIN = {'Crewpostor', 'Accumulator', 'Cherokious', 'Duality', 'Hypocrite', 'Phantasm', 'Haunter',
            'Pawn', 'Specter', 'Workaholic', 'Terrorist', 'Speedrunner'}
PARTNERS = {'Romantic', 'Lawyer', 'Follower', 'LovingCrewmate', 'LovingImpostor'}


@dataclass(frozen=True)
class Objective:
    profile: Strategy
    flags: frozenset[str]
    allegiance: str
    deceptive: bool
    task_focus: bool
    partner: bool
    risk: str = ''

    @property
    def hostile(self):
        return self.allegiance in {'impostor', 'coven', 'bloodlust', 'cultist', 'virus', 'necromancer',
                                   'jackal', 'killer'}

    @property
    def friendly(self):
        return self.allegiance == 'crew'


def compose(p, dead=False):
    mods = set(p['modifiers'])
    ghost = p['ghost'] if dead else ''
    ghost = ghost or next(iter(mods & GHOSTS), '') if dead else ''
    if dead and not ghost and p['basis'] in ('GuardianAngel', 'SpiritGuide'):
        ghost = p['basis']
    if p['role'] not in ROLES or ghost and ghost not in ROLES:
        return None
    strategy = ROLES[ghost or p['role']]
    name = strategy.name
    unknown = mods - MODIFIERS.keys() - GHOSTS
    flags = frozenset(MODIFIERS[m] for m in mods if m in MODIFIERS)
    conversions = {REPLACEMENTS[m][0] for m in (mods & REPLACEMENTS.keys())}
    risk = 'conflicting-allegiance' if len(conversions) > 1 else 'unknown-modifier' if unknown else ''
    side = strategy.faction
    if name == 'Bloodmoon':
        # This ghost can come from either side. A neutral must not acquire
        # an impostor allegiance just because both can use this button.
        side = 'impostor' if p['faction'] == 'Impostor' or 'Madmate' in mods else 'killer'
    elif name in MAD_MAIN or name == 'Minion':
        side = 'impostor'
    elif name in ('Deathknight', 'Necromancer'):
        side = 'necromancer'
    elif name in ('Jackal', 'Sidekick'):
        side = 'jackal'
    elif name == 'Cultist':
        side = 'cultist'
    elif name == 'Virus':
        side = 'virus'
    elif name == 'Facilitator':
        side = 'coven'
    elif name in ('Warden', 'GA', 'MeetingAngel', 'Haunter', 'Backstabber'):
        side = 'crew'
    elif name in ('EvilSpirit', 'RuthlessRomantic', 'Arsonist', 'Revolutionist') or (
            side == 'neutral' and strategy.killer and name != 'Sunnyboy'):
        side = 'killer'
    if conversions and not ghost:
        side = next(iter(conversions)) if len(conversions) == 1 else 'unknown'
    deception = side not in ('crew', 'neutral') or name in ANTI_CREW or name in {
        'Jester', 'Executioner', 'Terrorist', 'SoulHunter', 'Maverick', 'Doomsayer', 'Innocent'}
    tasks = name in TASK_WIN or side == 'crew' and (strategy.strict_tasks or strategy.task_effect or
        strategy.approach == 'rush' or flags & {'rush', 'extra', 'deadline', 'recharge'})
    return Objective(strategy, flags, side, deception, bool(tasks), name in PARTNERS or 'partner' in flags, risk)
