"""Per-actor role logic. The client always rechecks permissions and observations."""
from __future__ import annotations

from collections import Counter
from math import hypot

from private_classic import Clause
from private_social import Decision, ROOMS
from private_chains import PersonalSequence
from private_clues import likely_teams

ATTACKS = {'strike', 'hit', 'double', 'honk'}
CONTACT = {'stay', 'bump'}
RECRUITERS = {'Cultist', 'Necromancer', 'Jackal', 'Deathknight', 'Virus', 'Gangster', 'Sidekick',
              'LovingCrewmate', 'LovingImpostor', 'Romantic'}
INTERVAL = {'vitals': 14200, 'pet': 6100, 'morph': 8200, 'act': 8700, 'vent': 8600, 'hit': 1600,
            'protect': 8300, 'guide': 14600, 'double': 2100, 'vanish': 7600, 'cycle': 3700, 'shop': 5000}
# Button hooks have a fixed order, shared with RoleSignals.OwnHooks.
HIT, PET, ENTER, EXIT, SHIFT, VANISH, JUDGE, SELECT, VOTE, SAB = (1 << i for i in range(10))


def gap(v, target):
    return hypot(v['x'] - target['x'], v['y'] - target['y'])


class Tactics(PersonalSequence):
    """Shared mechanics for one actor. A rule is an ordered verb, predicate, subject."""
    def observe_role(self):
        self.cues = set(self.s['cues']) | set(self.details.get('codes', ()))
        self.signs = {x['player']: x for x in self.s['signs']}
        self.alarm = {x['system'] for x in self.v['alarms']}
        self.dark = 7 in self.alarm
        self.finished = self.s['total'] > 0 and self.s['done'] >= self.s['total']
        # A spent living role can leave 0 on its use counter. Ghost casts
        # have their own button and timer and don't spend those charges.
        self.has_charge = (self.v['dead'] and self.p['basis'] in ('GuardianAngel', 'SpiritGuide') or
                           self.p['charges'] < 0 or self.p['charges'] >= 1)
        self.ready_attack = (not self.v['dead'] and (self.p['kill'] or self.s['pet_attack']) and
                             self.p['cooldown'] <= 0 and self.now >= self.details['attack_at'] and
                             ('first_block' not in self.flags or self.meetings > 0) and
                             ('dark_kill' not in self.flags or self.dark))
        self.available = (self.p['ability_ready'] and self.now >= self.details['ability_at'] and
                          not self.s['blocked'])
        self.constrained = 'training' in self.flags and self.meetings == 0
        self.near = sorted((q for q in self.v['nearby'] if q['id'] >= 0 and q['targetable']),
                           key=lambda q: q['distance'])
        self.allies = {x['id'] for x in self.p['allies']}
        conversions = set(self.p['modifiers']).intersection(
            ('Madmate', 'Bloodlust', 'Charmed', 'Contagious', 'Entranced', 'Undead'))
        if conversions and not self.v['dead']:
            # A previous team's displayed label cannot bind a new objective.
            self.allies.clear()
        if self.v['dead']:
            # Only carry affiliations this actor already knew as a living
            # participant. Never use a spectator roster for a ghost action.
            self.allies.update(self.remembered_allies)
        self.marked = set()
        self.danger = set()
        self.good = set()
        for i, sign in self.signs.items():
            marks = sign['marks']
            badge = sign.get('badge', '')
            title = sign['title'].removesuffix('EHR')
            side = self.objective.allegiance
            if (badge == 'cohort' or self.role == 'EvilSpirit' and badge == 'summoner' or
                    badge == 'friendly' and not conversions or
                    side == 'necromancer' and title in ('Necromancer', 'Deathknight') or
                    side == 'jackal' and title in ('Jackal', 'Sidekick') or
                    side == 'cultist' and title == 'Cultist' or side == 'virus' and title == 'Virus' or
                    side == 'coven' and title == 'Siren'):
                self.allies.add(i)
            if sign['designated'] or '♦' in marks or badge in ('marked', 'doused', 'instruction'):
                self.marked.add(i)
            if self.objective.partner and ('♥' in marks or badge == 'partner' or
                                           self.role == 'Lawyer' and '♦' in marks):
                self.partners.add(i)
            if badge in ('shortlist', 'suspect') and i not in self.allies and self.objective.friendly:
                # A Psychic's red list is a group lead, not a role reveal.
                self.book.suspicions[i] = max(self.book.suspicions[i], .82 if badge == 'shortlist' else 1.45)
            if (sign['threat'] or badge == 'rival') and i not in self.allies:
                self.danger.add(i)
                if self.objective.friendly:
                    self.book.suspicions[i] = max(self.book.suspicions[i], 4)
            if sign['friendly'] or badge == 'revealed-crew':
                self.good.add(i)
            if sign['clue'] and self.role == 'NoteKiller' and 'clue' in self.cues:
                value = sign['clue']
                prev = self.clues.get(i, '_' * len(value))
                if len(prev) == len(value):
                    self.clues[i] = ''.join(a if b == '_' else b for a, b in zip(prev, value))
            if sign['clue'] and self.role == 'Decryptor':
                teams = likely_teams(sign['clue'])
                if teams and teams <= {'coven', 'impostor'}:
                    self.book.suspicions[i] = max(1.7, self.book.suspicions[i])
                elif teams == {'crew'}:
                    self.book.trust[i] = max(.8, self.book.trust[i])
        if self.role == 'Observer' and self.meetings and not self.v['dead']:
            for q in self.near:
                if 'observed-shield-' + str(q['id']) in self.cues:
                    self.witnesses.add(q['id'])
                    # A guard animation makes the subject worth staying by.
                    # It cannot identify the source or prove an attempted kill.
                    self.observing = q['id']
                    self.observing_since = self.now
        if self.v['meeting'] and self.objective.partner:
            live = {q['id'] for q in self.v['meeting']['players'] if not q['dead'] and not q['disconnected']}
            self.partners.intersection_update(live)
        self.allies |= self.partners
        if not self.v['dead']:
            self.remembered_allies = set(self.allies)
        self.enemies = [q for q in self.near if q['id'] not in self.allies and not q['ally']]
        self.lone = len(self.v['nearby']) == 1 and bool(self.enemies)
        self.recent = bool(self.book.report and 0 <= self.now - self.book.report[0] < 5000 or
                           self.book.last_kill and self.now - self.book.last_kill < 5000)
        self.under_pressure = any(self.suspicion(q['id']) >= 1.3 or q['id'] in self.danger for q in self.enemies)
        self.observe_sequence()
        self.urgent = bool(self.cues & {'warning', 'danger', 'alarm', 'starve', 'exposed'} or
                           0 <= self.s['timer'] < 12 or self.flags & {'deadline', 'urgent_attack'})
        if self.v['bodies'] and self.policy.approach == 'investigate':
            for q in self.near:
                if any(gap(q, b) <= 2.2 for b in self.v['bodies']):
                    self.witnesses.add(q['id'])
        if self.role == 'Witness' and self.last_target >= 0 and self.now - self.last_action < 4300:
            if 'alarm' in self.cues:
                self.book.suspicions[self.last_target] = 4.1
            elif 'checkmark' in self.cues:
                self.book.trust[self.last_target] = 1.
        if self.role == 'Leery':
            candidate = self.near[0]['id'] if self.near and self.near[0]['distance'] <= 1.45 and not any(
                z['id'] != self.near[0]['id'] and z['distance'] <= self.near[0]['distance'] + .12
                for z in self.v['nearby']) else -1
            if 'noncrew' in self.cues and 'noncrew' not in self.last_cues and candidate >= 0 and (
                    candidate == self.observing and self.now - self.observing_since >= 1000):
                self.book.suspicions[candidate] = max(self.book.suspicions[candidate], 2.15)
                self.visited.add(candidate)
            if candidate != self.observing:
                self.observing = candidate
                self.observing_since = self.now
        if self.role == 'Patroller':
            for signal in self.cues:
                if signal.startswith('patrol-'):
                    _, boost, sector = signal.split('-')
                    if sector.isdigit() and 1 <= int(sector) <= 14:
                        self.patrol[boost] = int(sector)
        if self.role == 'Generator' and self.last_purchase:
            verb, at = self.last_purchase
            rejected = [s[6:] for s in self.cues - self.last_cues if s.startswith('price-')]
            if len(rejected) == 1 and rejected[0].isdigit() and 0 <= self.now - at <= 2200:
                self.prices[verb] = int(rejected[0])
                self.last_purchase = None
        if self.role == 'Adventurer':
            if 'craft-menu' not in self.cues:
                self.cycled_recipes.clear()
            for cue in self.cues - self.last_cues:
                if cue.startswith('crafted-') and not self.item:
                    self.item = cue[8:]
                    self.metrics['craft_notice'] += 1
        if self.role == 'Bargainer':
            if 'in-shop' in self.cues and not self.shop_visit:
                self.shop_visit = True
                self.shop_at = self.now
                self.shop_offers.clear()
            elif 'in-shop' not in self.cues and self.shop_visit:
                self.shop_visit = False
                self.shop_next = self.now + 17000
        self.last_cues = self.cues.copy()
        display = self.s['instrument']
        if display:
            if display['function'] == 'vitals':
                found = set(display['down'])
                if self.vitals is not None and found - self.vitals:
                    self.fresh_death = self.now
                self.vitals = found
            elif display['function'] == 'tracker':
                self.track = display['bearing'], self.now + display['remaining']
        if self.role == 'Gaslighter':
            self.benefit = bool(self.cues & {'knight', 'shield'}) or self.meetings % 4 in (1, 3)
        self.attack_range = max(0., self.p['range'])
        if 'short' in self.flags:
            self.attack_range = min(self.attack_range, 1.)
        if self.s['pet_attack']:
            self.attack_range = min(1.8, self.attack_range or 1.5)
        self.mode_allowed = not self.v['dead'] and (self.p['pet'] and self.details['pet'] and
                                                     not self.constrained and self.available)
        self.elapsed = self.now - self.opened

    def suspicion(self, player):
        return (self.book.guesses[player] + self.book.suspicions[player] - self.book.trust[player]
                + 1.8 * (player in self.danger) - .5 * (player in self.good))

    def cover_priority(self, q):
        """Nearby pressure is a reason to protect a player, never a role reveal."""
        i = q['id']
        danger = max((self.suspicion(other['id']) for other in self.near
                      if other['id'] != i and gap(other, q) < 2.3), default=0.)
        return (self.suspicion(i) + q['distance'] * .48 - min(3., max(0., danger)) -
                1.2 * (i in self.partners) - .9 * (i in self.good))

    def safe_opportunity(self, target):
        # Unidentified silhouettes are still possible witnesses. An arrow
        # never identifies a victim or tells us who else can see us.
        if target not in {q['id'] for q in self.enemies}:
            return False
        witnesses = [q for q in self.v['nearby'] if q['id'] != target and
                     (q['id'] < 0 or q['id'] not in self.allies and not q.get('ally'))]
        if not witnesses:
            return True
        if len(witnesses) > 1:
            return False
        distant = witnesses[0]['distance'] > 2.3
        return distant and (self.dark or self.elapsed > 50000 or self.urgent)

    def ripe_seed(self):
        # EHR 8.0.3 Farmer.OnPet uses !DistanceWithinRange for spawned
        # seeds. The largest configured harvest distance is five units.
        return next((entry for entry in self.farm if entry[0] < self.meetings and
                     hypot(self.v['x']-entry[1][0], self.v['y']-entry[1][1]) > 5.25), None)

    def shop_input(self):
        if 'in-shop' not in self.cues:
            # The public Admin table and Security console, not the room doors.
            places = ((24, 6, 3.48, -8.62), (25, 11, -13.06, -2.45))
            for n, area, x, y in sorted(places, key=lambda p: hypot(p[2]-self.v['x'], p[3]-self.v['y'])):
                d = Decision('roam', n)
                if area != self.s['restricted'] and self.allowed(d):
                    if hypot(x-self.v['x'], y-self.v['y']) < 1.25:
                        self.shop_next = self.now + 5500
                        return
                    return d
            return
        offer = next((x for x in self.cues if x.startswith('offer-')), '')
        price = next((int(x[6:]) for x in self.cues if x.startswith('price-') and x[6:].isdigit()), None)
        useful = (offer in ('offer-band-aid', 'offer-energy-drink', 'offer-lens-of-truth') and
                  'owned-' + offer[6:] not in self.cues and price is not None and price <= self.p['charges'])
        if useful or not offer or offer in self.shop_offers or self.now - self.shop_at > 18000:
            # Leaving the device buys the selected offer. Walking alone is no proof of purchase.
            return Decision('roam', 16 if self.v['x'] < 0 else 17)
        if self.mode_allowed and self.s['pet_skill'] and not self.s['pet_attack']:
            return Decision('pet')
        if self.available and not self.constrained:
            if self.p['basis'] == 'Phantom' and self.s['hooks'] & VANISH and not self.p['invisible']:
                return Decision('vanish')
            if self.p['basis'] == 'Shapeshifter' and self.s['hooks'] & SHIFT and not self.p['shifted'] and self.enemies:
                return Decision('shift', self.enemies[0]['id'])
            if self.s['hooks'] & SAB:
                return self.divert(special=True)

    def targets(self, c):
        name = c.subject
        if not name:
            return [None]
        choices = []
        for q in self.near:
            i = q['id']
            positive = name in ('trust', 'ally', 'partner', 'friendly')
            if (i in self.allies or q['ally']) and not positive and not (name == 'last' and c.verb in CONTACT):
                continue
            sign = self.signs.get(i, {})
            marks = sign.get('marks', '')
            level = self.suspicion(i)
            if name == 'ally' and i not in self.allies:
                continue
            if name == 'ally' and c.verb in ATTACKS:
                if (not q['ally'] or self.s['pet_attack'] or 'Bloodlust' in self.p['modifiers'] or
                        self.p['faction'] != 'Coven' or self.role in ('Shadow', 'Timelord') and self.s['necronomicon']):
                    continue
                if self.role == 'Empress' and 'support-spell' not in self.cues:
                    continue
            if name == 'partner' and i not in self.partners:
                continue
            if name == 'friendly' and i not in self.good:
                continue
            if name == 'marked' and i not in self.marked:
                continue
            if name == 'recruit' and sign.get('title') not in RECRUITERS and '♥' not in marks:
                continue
            if name == 'quarry' and '!' not in marks:
                continue
            if name == 'doused' and '▲' not in marks or name == 'dry' and ('▲' in marks or '△' in marks):
                continue
            if self.role == 'Revolutionist' and c.trigger == 'fresh' and ('●' in marks or '○' in marks):
                continue
            if name == 'last' and self.last_target != i:
                continue
            if name == 'trust' and level > .8 and i not in self.allies:
                continue
            if name == 'unknown' and i in self.good | self.danger and self.role in ('Investigator', 'Tracker', 'Analyst'):
                continue
            if self.role == 'Visionary' and name == 'unknown' and i in self.good | self.danger:
                continue
            if self.role == 'Traitor' and i in self.danger and c.verb in ATTACKS:
                continue
            if c.trigger in ('fresh', 'second', 'pairmark') and i in self.visited:
                continue
            if c.trigger in ('fresh', 'pairmark') and sign.get('badge') in ('marked', 'doused', 'invited'):
                continue
            if c.verb in ATTACKS and (q['distance'] > self.attack_range or
                    'isolated' in self.flags and len([x for x in self.v['nearby']
                                                      if x['distance'] <= self.attack_range]) != 1):
                continue
            cost = q['distance']
            if c.verb == 'protect' and self.role in ('GA', 'GuardianAngel', 'Warden', 'Minion'):
                # A close pair could be a chase. Respond to proximity, not to
                # an unseen attack timer or the real role of the second player.
                if any(other is not q and gap(q, other) < 1.7 for other in self.near):
                    cost -= 1.6
            if name == 'trust':
                cost += level - 2 * (i in self.allies) - .6 * (i in self.good)
                if self.role in ('Medic', 'Crusader', 'GuardianAngel', 'GuardianAngelEHR', 'Aid'):
                    cost = self.cover_priority(q)
            elif name == 'suspect':
                cost -= level
            elif name in ('prey', 'unknown'):
                cost -= 2 * (i in self.marked)
                if name == 'unknown' and self.role in ('Tracker', 'Investigator', 'Analyst', 'Witness'):
                    cost += 2.5 * (i in self.visited) - min(2., max(0., level))
                if self.role == 'Visionary' and i in self.danger:
                    cost -= 1.6
            choices.append((cost, i, q))
        return [q for _, _, q in sorted(choices)]

    def trigger(self, c, q):
        t = c.trigger
        i = q['id'] if q else -1
        level = self.suspicion(i) if i >= 0 else max((self.suspicion(p['id']) for p in self.near), default=0.)
        sig = self.s
        now = self.now
        since = now - self.last_action
        cues = self.cues
        marked = self.last_action > 0 and i in (-1, self.last_target) and 800 < since < 38000
        state = self.issued
        age = now - self.casts[c.verb] if self.casts[c.verb] else self.elapsed
        moved = self.point and hypot(self.point[0] - self.v['x'], self.point[1] - self.v['y'])
        if self.role == 'Dad':
            if t == 'warning':
                funds = self.p['charges']
                return (funds > 0 and self.last_spend != (funds, sig['done'], self.meetings) and
                        ('dad-buy' in cues or 'dad-here' not in cues and ('dad-low' in cues or funds >= 10)))
            if t == 'earned':
                return 'dad-milk' in cues and not self.urgent and not state[c] and sig['done'] > 0
            if t == 'selected':
                return ('dad-vision' in cues and not self.urgent and 'dad-low' not in cues and
                        self.dark and not state[c])
        if self.role == 'Farmer' and t == 'earned':
            return 'seed' in cues and not self.ripe_seed() and not self.alarm
        if self.role == 'Bargainer' and t == 'earned':
            return 'in-shop' in cues or (self.p['charges'] >= 1 and now >= self.shop_next and not self.alarm)
        if self.role in ('Sidekick', 'Jackal') and c.verb == 'strike' and self.p['charges'] >= 1:
            return False
        if self.role == 'Generator':
            charges = self.p['charges']
            reserve = self.prices['kill']
            if t == 'charged':
                return charges >= reserve
            if t == 'surplus':
                return charges >= self.prices['shift'] + reserve + 6 and not self.p['shifted']
            if t == 'spent':
                return self.p['shifted'] and charges <= reserve + 2
            if t == 'escape':
                return self.under_pressure and charges >= self.prices['vent'] + reserve
        if self.role == 'Silencer':
            basis = self.p['basis']
            if t == 'fresh':
                button = {'Impostor': 'hit', 'Shapeshifter': 'morph', 'Phantom': 'vanish'}.get(basis)
                return c.verb == button and not self.issued[c] and i not in self.marked
            if c.verb == 'strike' and basis == 'Impostor' or c.verb == 'double' and basis != 'Impostor':
                return False
        if self.role == 'Patroller' and c.verb == 'card':
            return not self.patrol and not state[c] and self.v['area'] not in ('Hallway', '')
        if self.role == 'Tundra' and c.verb == 'strike':
            # Same attack button on both sides of the change. Before the
            # book, wait for an isolated target. Empowered attacks can also
            # freeze neighbors, so never risk a teammate we can see. Do
            # not read host-only radii, victim timers or unseen players.
            if not q or not q.get('visible', True):
                return False
            visible = [p for p in self.v['nearby'] if p.get('visible', True)]
            if not sig['necronomicon']:
                return len(visible) == 1
            return not any(p['ally'] or p['id'] in self.allies for p in visible)
        if self.role == 'Rogue' and c.verb == 'strike':
            if 'rogue-room' in cues and sig['region'] and self.elapsed < 55000:
                if sig['region'] >= len(ROOMS) or self.book.room != ROOMS[sig['region']]:
                    return False
            if 'rogue-person' in cues and self.elapsed < 55000:
                return self.lone and self.marked == {i}
        if self.role == 'Vengeance' and self.revenge is not None and i not in self.marked:
            return False
        if self.role == 'Illusionist':
            sampled = {p for p, sign in self.signs.items() if sign.get('badge') == 'marked'}
            if t == 'book':
                return sig['necronomicon'] and sampled == {i}
            if t == 'second':
                return (len(sampled) == 1 and i not in sampled and since > 750 and
                        not sig['necronomicon'] and self.last_verb == 'hit')
            if t == 'fresh' and sampled:
                return False
        if self.role == 'Empress' and t == 'fresh' and 'support-spell' in cues:
            return False
        if self.role == 'Simon':
            if t == 'cycle':
                return ('simon-do' in cues and not state[c] and not self.prepared and not self.visited and
                        not self.casts['vent'] and self.meetings % 2 == 1 and bool(self.near))
            if t in ('fresh', 'marked') and self.casts['vent']:
                return False
            if t == 'fresh' and self.last_verb == 'card' and since < 1200:
                return False
        if self.role in ('Ninja', 'Warlock', 'Undertaker', 'Simon'):
            if t in ('marked', 'remote_mark'):
                return self.can_activate_mark()
            if self.prepared and (self.role != 'Simon' or t != 'fresh' or len(self.visited) >= 2):
                return False
            if self.role == 'Warlock' and ((c.verb == 'double' and 'strike-wait' in cues) or
                                         (c.verb == 'hit' and 'curse-wait' in cues)):
                return False
            if self.role == 'Ninja' and c.verb == 'hit' and (self.p['shifted'] or self.p['invisible']):
                return False
        if self.role == 'Sniper' and self.aim and c.verb in ATTACKS:
            return False
        if t == 'close':
            return q is not None
        if t == 'lone':
            # Long stalemates and active disruption allow a riskier visible strike.
            return self.lone or len(self.enemies) == 1 and len(self.near) <= 2 and (
                self.dark or self.urgent or self.elapsed > 53000 or self.p['shifted']) or (
                self.elapsed > 92000 and len(self.near) <= 3)
        if t == 'armed':
            return self.ready_attack
        if t == 'fresh':
            return (i not in self.visited and self.has_charge and
                    (not self.channelled or self.last_target < 0 or since > 6500))
        if t == 'second':
            return self.last_target >= 0 and i != self.last_target and state[c] == 0 and since > 700
        if t == 'channel':
            return self.last_target >= 0 and since < 6600
        if t == 'once':
            if self.role == 'MeetingAngel' and self.meetings < self.next_protection:
                return False
            return state[c] == 0 and self.has_charge
        if t == 'danger':
            return self.under_pressure or self.recent or self.lone and self.elapsed > 12000
        if t == 'threat':
            return level > .9 or self.recent and len(self.near) <= 2
        if t == 'lone_suspect':
            return self.lone and level > 1.5
        if t == 'proven':
            # A rumor or a pile of unverified accusations never authorizes a
            # shot. Keep away from a personally cleared or protected player.
            return (i not in self.allies | self.good and
                    (i in self.danger or level >= 3.8 and
                     (self.book.guesses[i] >= 1.6 or self.book.suspicions[i] >= 3.8)))
        if t == 'traffic':
            if self.role == 'Mycologist':
                return (self.available and any(q['id'] not in self.marked and q['distance'] < 2.8
                                               for q in self.enemies) and self.elapsed > 1700 and not self.alarm)
            return len(self.near) >= 2 and self.elapsed > 4200
        if t == 'chase':
            return bool(self.enemies) and (not q or q['distance'] > 1)
        if t == 'scene':
            if self.role in ('Altruist', 'Occultist'):
                return bool(self.v['bodies'] and 'report-mode' in cues and not state[c] and self.has_charge)
            return bool(self.v['bodies'])
        if t == 'recent':
            return self.recent or now - self.fresh_death < 3400
        if t == 'designated':
            return i in self.marked and (self.role not in ('BountyHunter', 'HeadHunter')
                                         or self.safe_opportunity(i))
        if t == 'marked':
            if self.role == 'Sentry':
                return 'monitoring' in cues and 'room-read' not in cues and (not self.last_action or since > 6700)
            return bool(marked and state[c] < max(1, len(self.visited)) and
                        (self.role not in ('Sentry', 'Centralizer', 'Ninja', 'Simon', 'Warlock') or since > 3400))
        if t == 'unseen':
            return not self.v['bodies'] and len(self.v['nearby']) <= 1 and self.elapsed > 4400
        if t == 'pair':
            return len(self.enemies) >= 2
        if t == 'witnessed':
            return len(self.near) >= 2 and level >= .5
        if t == 'cooling':
            return not self.ready_attack and not self.v['in_vent']
        if t == 'charged':
            return ('full' in cues or 'chronometer' in cues or 'charged' in cues or
                    self.role == 'Chronomancer' and self.confirmed_kills and self.ready_attack or
                    self.elapsed > 15500 and self.has_charge)
        if t == 'urgent':
            return self.urgent
        if t == 'surplus':
            return self.p['charges'] >= 3
        if t == 'finished':
            return self.finished and (c.verb != 'hit' or level >= 2)
        if t == 'eligible':
            return self.role != 'Thief' or level >= 2.5 or i in self.danger
        if t == 'fallback':
            if self.role in ('BountyHunter', 'HeadHunter'):
                if any(other['id'] in self.marked for other in self.enemies):
                    return False
                return self.elapsed >= 46000 and self.safe_opportunity(i)
            return self.elapsed >= 46000 and (self.lone or self.dark)
        if t == 'focus':
            return self.last_target >= 0 and since > 1800
        if t == 'obscured':
            return self.dark or self.p['invisible'] or 0 < since < 4800 and self.last_verb in {'act', 'card', 'vanish'}
        if t == 'hidden':
            if self.role == 'Chameleon':
                return self.p['invisible'] and (not self.last_action or since > 9100)
            return self.p['invisible'] or 'active' in cues or self.last_verb in ('act', 'vent') and since < 4900
        if t == 'interval':
            return age >= (3200 if self.role == 'Vector' else 9500)
        if t == 'escape':
            return self.under_pressure or bool(self.book.last_kill and now - self.book.last_kill < 7100) or (
                c.verb == 'revert' and self.p['shifted'] and self.elapsed > 23000)
        if t == 'earned':
            return sig['done'] + self.confirmed_kills > state[c] or bool(cues & {'card', 'money', 'drink'})
        if t == 'unselected':
            return not state[c] and not cues.intersection({'selected', 'chosen'}) and self.elapsed > 3200
        if t == 'selected':
            return bool(self.casts['cycle'] or 'chosen' in cues or self.role == 'Dad' and 'milk' in cues)
        if t == 'remote_mark':
            return bool(marked and moved and moved > 2.6)
        if t == 'remote':
            return self.v['area'] not in ('Security', 'Cafeteria') and not self.near
        if t == 'room':
            if self.role == 'Sentry' and 'monitoring' in cues:
                return False
            return self.v['area'] not in ('Hallway', '') and self.v['area'] not in self.rooms_used and self.elapsed > 4700
        if t == 'safe':
            if self.role == 'Tunneler' and 'tunnel-mark' in cues:
                return False
            return not state[c] and not self.under_pressure and not self.alarm and self.elapsed > 5300
        if t == 'paired':
            return state[c] == 0 and self.elapsed > 3400 or state[c] == 1 and bool(moved and moved > 7)
        if t == 'firework':
            return self.can_place_firework()
        if t in ('aim', 'lined'):
            if t == 'aim':
                return bool(q and self.lone and q['distance'] > 1.9 and not self.aim)
            return self.lined_up(q) and 'sight-aligned' in cues and since >= 1450
        if t == 'outnumber':
            return len(self.enemies) >= 3 and len(self.enemies) == len(self.near) and bool(self.allies)
        if t == 'wipe':
            return not self.alarm and bool(self.enemies) and len(self.enemies) == len(self.near)
        if t == 'shifted':
            return self.p['shifted']
        if t == 'peace':
            return not self.alarm and self.lone
        if t == 'critical':
            if self.role == 'Mechanic':
                return bool(self.alarm and not state[c] and not self.details['awaiting'])
            return bool(self.alarm)
        if t == 'dark':
            return self.dark or self.under_pressure
        if t == 'clear':
            return self.lone and not any(q['id'] == -1 for q in self.v['nearby'])
        if t == 'device':
            return bool(cues & {'camera', 'vitals', 'adm', 'device'}) or self.v['area'] in ('Admin', 'Security')
        if t == 'revealed':
            return i in self.good
        if t == 'disguise':
            return level > .75 or 'alert' in cues
        if t == 'warning':
            return self.urgent
        if t == 'renew':
            return self.urgent or age > (10500 if self.role == 'Addict' else 17000)
        if t == 'blocked':
            return bool(cues & {'blocked', 'door'})
        if t == 'suspect_vent':
            return bool(self.under_pressure or 'vent' in cues and 'alert' in cues)
        if t == 'fresh_vent':
            return any(p['id'] not in self.vents_used for p in self.v['vents'])
        if t == 'book':
            return sig['necronomicon']
        if t == 'crisis':
            return level >= 3.8 or self.urgent and not self.alarm
        if t == 'revive':
            return bool(self.v['bodies'] and 'revive-mode' in cues and 'reviving' not in cues and
                        (self.role == 'Altruist' or self.has_charge))
        if t == 'potion':
            return 'potion' in cues or sig['done'] > state[c]
        if t == 'harvest':
            return self.ripe_seed() is not None
        if t == 'soul':
            return self.meetings > 0 and ('soul' in cues or self.v['bodies'])
        if t == 'points':
            return self.has_charge and self.ready_attack
        if t == 'store':
            return self.ready_attack and not self.enemies and state[c] < 3
        if t == 'spent':
            return not self.has_charge
        if t == 'spell':
            return ('spell' not in cues and 'hex' not in cues and self.role != 'Empress' and not state[c]) or (
                self.role == 'Empress' and self.available and
                (('frost-spell' in cues and not sig['necronomicon'] and
                  any(x['ally'] and x['id'] not in self.visited for x in self.near)) or
                 ('support-spell' in cues and self.enemies and not any(
                     x['ally'] and x['id'] not in self.visited for x in self.near))))
        if t == 'buff':
            return 'support-spell' in cues and i not in self.visited if self.role == 'Empress' else 'encourage' in cues
        if t == 'form':
            return not self.ready_attack and not self.last_action or ('sus' not in cues and since > 9000)
        if t == 'drag':
            return bool(marked and since > 3000 and self.lone)
        if t == 'pairmark':
            return len(self.visited) < 2
        if t == 'complete':
            return len(self.visited) >= 2
        if t == 'hot':
            return 'overheat' in cues or 'hot' in cues or age > 19500
        if t == 'ignite':
            if self.role == 'Arsonist':
                if c.verb == 'hit':
                    return self.p['kill'] and ('ignite-ready' in cues or 'full' in cues)
                return 'ignite-ready' in cues and not self.p['kill']
            return ('ignite-ready' in cues or 'ignite' in cues and 'ready' in cues or
                    'vent-win' in cues or
                    'full' in cues and self.role == 'Revolutionist' or self.role == 'Revolutionist' and
                    ('win' in cues or 'vent' in cues and sig['timer'] >= 0))
        if t == 'accumulated':
            return self.finished or sig['done'] >= 2 and self.urgent
        if t == 'benefit':
            return self.benefit
        if t == 'harm':
            return not self.benefit
        if t == 'defect':
            return len(self.near) > 1 and len(self.danger) > 1 and i in self.good
        if t == 'bullets':
            return self.lone and (self.p['charges'] >= 1 or sig['done'] > state[c])
        if t == 'quota':
            return (i in self.danger or i in self.good or self.elapsed > 18500) and self.lone
        if t == 'kill_turn':
            return 'kill' in cues and 'task' not in cues or self.confirmed_kills <= sig['done']
        if t == 'infected':
            # A partner glyph or other neutral designation is not an infection.
            return self.signs.get(i, {}).get('badge') == 'marked' if self.role == 'Mycologist' else i in self.marked
        if t == 'trapped':
            return bool(cues & {'web', 'trap', 'frozen'})
        if t == 'rampage':
            return not self.ready_attack and bool(self.enemies or self.elapsed > 12000)
        if t == 'stone':
            return self.confirmed_kills > state[c] or 'stone' in cues
        if t == 'weapon':
            return len(self.enemies) > 1 and 'axe' not in cues or self.lone and 'sword' not in cues
        if t == 'doom':
            return 'doom' in cues and self.urgent
        if t == 'upgrade':
            return bool(self.meetings and 'upgrade' in cues and state[c] < 2 and 'cooldown' not in cues)
        if t == 'objective':
            return 'rogue-vent' in cues if c.verb == 'vent' else 'morph-ready' in cues and self.lone
        if t == 'risk':
            return self.urgent and not state[c] and 'risk' not in cues
        if t == 'low_risk':
            return self.urgent and 'risk' in cues and not state[c]
        if t == 'craft':
            if self.item or self.alarm or now < self.lantern_until or not self.mode_allowed:
                return False
            if 'craft-menu' in cues:
                return 'affordable' in cues and 'recipe-rng' not in cues
            return 'materials' in cues and (state[c] == 0 or age > 18000)
        if t == 'item':
            if 'craft-menu' in cues or not self.item or since < 1300:
                return False
            if q:
                return (self.item, c.subject) in {('shield', 'trust'), ('gun', 'suspect'),
                        ('prediction', 'unknown')} and (self.item != 'gun' or level >= 3.8)
            return self.item == 'wrench' and self.alarm or self.item == 'lantern' and (self.dark or bool(self.near)) or (
                self.item == 'portal' and self.under_pressure)
        if t == 'cycle':
            return 'shield' not in cues and 'speed' not in cues and state[c] < 6
        if t == 'budget':
            return 0 <= sig['timer'] <= (29 if 'speed' in cues else 14) and bool(cues & {'speed', 'shield'})
        if t == 'stat':
            return state[c] < 3 and 'buff-vision' not in cues and not self.casts['vanish']
        if t == 'tune':
            return 'buff-vision' in cues and not state[c]
        if t == 'primed':
            return self.casts['vanish'] and since > 830
        if t == 'supply':
            return ('workshop-vent' in cues and not self.alarm and bool(self.near) or
                    'vent-stock' not in cues and (not state[c] or age > 21000) and
                    'workshop-ready' not in cues and not self.alarm)
        if t == 'recipe':
            if self.role == 'Adventurer':
                selected = {x for x in cues if x.startswith('recipe-')}
                return ('craft-menu' in cues and not self.item and len(selected) == 1 and
                        not self.cycled_recipes.intersection(selected) and len(self.cycled_recipes) < 7 and
                        ('recipe-rng' in cues or 'affordable' not in cues and 'materials' in cues))
            return ('workshop-menu' in cues and 'workshop-ready' not in cues and
                    self.v['area'] not in self.rooms_used and self.v['area'] not in self.switched_at and
                    state[c] < 4 and bool(self.s['hooks'] & SAB))
        if t == 'mix':
            return ('workshop-ready' in cues and 'workshop-menu' in cues and
                    self.v['area'] not in self.rooms_used and self.mode_allowed)
        if t == 'equipped':
            return 'workshop-attack' in cues
        raise ValueError('Unknown Classic predicate')

    def rule_input(self, c, q):
        """Pick a real button from the current basis and EHR hook profile."""
        verb = c.verb
        target = q['id'] if q else -1
        hooks = self.s['hooks']
        basis = self.p['basis']
        ghost = self.v['dead']
        if ghost and verb not in ('guide', 'protect'):
            return
        if verb in ('protect', 'guide') and not ghost:
            return
        if verb in CONTACT:
            if q and q['distance'] > .71:
                return Decision('follow', target)
            return
        if verb == 'note':
            if q:
                self.witnesses.add(target)
            return
        if verb == 'clean':
            return self.find_body(True)
        if verb == 'call':
            return self.call()
        if verb == 'shop':
            if self.role == 'Bargainer':
                return self.shop_input()
            return self.divert(special=True)
        if verb in ATTACKS:
            if not self.ready_attack or not q:
                return
            if q['ally'] or target in self.allies:
                if (c.subject == 'ally' and verb == 'hit' and q['ally'] and self.p['kill'] and
                        not self.p['immobile'] and not self.s['pet_attack'] and self.p['faction'] == 'Coven'):
                    return Decision('kill', target, 1)
                return
            if self.s['pet_attack']:
                if self.mode_allowed and q is self.near[0] and not any(
                        other['id'] != target and other['distance'] <= q['distance'] + .12 for other in self.v['nearby']):
                    return Decision('pet', target)
                return
            if self.p['kill'] and not self.p['immobile']:
                if verb == 'double' and self.role == 'Illusionist':
                    # This role samples on the first use and kills on a later use on the same sample.
                    return Decision('kill', target)
                return Decision('double' if verb == 'double' else 'kill', target)
            return
        if verb == 'revert' and self.p['shifted']:
            return Decision('revert')
        if verb == 'vent':
            return self.vent(c.trigger)
        if c.trigger == 'ignite' and 'vent-win' in self.cues:
            return self.vent('ignite')
        if not self.available or self.p['immobile']:
            return
        if verb == 'vitals' and basis == 'Scientist' and self.p['options']['vital_battery'] > 0:
            return Decision('vitals')
        if verb == 'track' and basis == 'Tracker' and q and q['distance'] <= 1.5:
            return Decision('track', target)
        if verb == 'guide' and basis == 'SpiritGuide' and q and self.s['images'] and 14 not in self.alarm:
            if q['distance'] > 1.8:
                return Decision('follow', target)
            return Decision('guide', target, self.rng.choice(self.s['images']))
        if verb == 'protect' and basis == 'GuardianAngel' and q:
            return Decision('protect' if q['distance'] <= 1.8 else 'follow', target)
        if verb in ('act', 'cycle', 'card', 'pet', 'commit', 'vanish', 'morph'):
            if self.constrained:
                return
            if self.role == 'Silencer' and verb == 'vanish':
                if (q and basis == 'Phantom' and hooks & VANISH and not self.p['invisible'] and
                        q is self.near[0] and q['distance'] <= self.attack_range + 1 and
                        not any(z['id'] != target and z['distance'] <= q['distance'] + .12 for z in self.v['nearby'])):
                    return Decision('vanish', target)
                return
            if self.role == 'Mycologist':
                # Default trigger is sabotage. Other configurations can
                # give this guest a different usable HUD button.
                if hooks & SAB and self.p['sabotage'] and 'Mischievous' not in self.p['modifiers']:
                    return self.divert(special=True)
                if basis == 'Phantom' and hooks & VANISH and not self.p['invisible']:
                    return Decision('vanish')
                if basis == 'Shapeshifter' and hooks & SHIFT and not self.p['shifted'] and self.enemies:
                    return Decision('shift', self.enemies[0]['id'])
                if self.mode_allowed and self.s['pet_skill'] and not self.s['pet_attack']:
                    return Decision('pet')
                return self.vent(c.trigger)
            if self.role == 'Sniper' and c.trigger in ('aim', 'lined') and q:
                step = 1 if c.trigger == 'aim' else 2
                if self.mode_allowed and self.s['pet_skill'] and not self.s['pet_attack']:
                    return Decision('pet', target, step)
                if basis == 'Phantom' and hooks & VANISH and not self.p['invisible']:
                    return Decision('vanish', target, step)
                if basis == 'Shapeshifter' and hooks & SHIFT:
                    if self.p['shifted'] and step == 2:
                        return Decision('revert', target, step)
                    if not self.p['shifted'] and step == 1:
                        return Decision('shift', target, step)
                return
            if (verb in ('act', 'cycle', 'card', 'pet') and self.mode_allowed and
                    self.s['pet_skill'] and not self.s['pet_attack']):
                if self.role == 'Cherokious' or self.role == 'Adventurer' and c.trigger == 'item' and q:
                    if not q or q['distance'] > 1.5 or q is not self.near[0] or any(
                            z['id'] != target and z['distance'] <= q['distance'] + .12 for z in self.v['nearby']):
                        return
                    return Decision('pet', target)
                return Decision('pet')
            if verb in ('cycle', 'act') and hooks & (ENTER | EXIT) and self.p['vent'] and (
                    verb == 'cycle' or basis not in ('Phantom', 'Shapeshifter')):
                return self.vent(c.trigger)
            if verb in ('act', 'card', 'vanish', 'commit', 'cycle') and basis == 'Phantom' and not self.p['invisible']:
                if hooks & VANISH or self.role in ('Phantom', 'PhantomEHR'):
                    return Decision('vanish')
            if verb in ('morph', 'act', 'commit', 'card') and basis == 'Shapeshifter' and not self.p['shifted']:
                other = q or next(iter(self.enemies), None)
                if other:
                    return Decision('shift', other['id'])
            if (verb in ('card', 'act') or verb == 'pet' and self.role == 'Rogue') and hooks & SAB:
                return self.divert(special=True)
            if verb in ('act', 'cycle') and hooks & (ENTER | EXIT):
                return self.vent(c.trigger)

    def power(self):
        if self.s['blocked'] or self.v['in_vent']:
            return
        rules = self.policy.rules
        if 'solo_kill' in self.flags:
            rules = (Clause('double' if self.s['hooks'] & HIT else 'strike', 'lone', 'prey'),) + rules
        if 'vitals' in self.flags:
            rules += (Clause('vitals', 'interval'),)
        if 'track' in self.flags:
            rules += (Clause('track', 'close', 'unknown'),)
        if 'vent' in self.flags:
            rules += (Clause('vent', 'escape'),)
        if 'note' in self.flags:
            rules += (Clause('note', 'scene', 'unknown'),)
        for c in rules:
            if c.verb in ATTACKS and not self.ready_attack:
                continue
            if self.casts[c.verb] and self.now - self.casts[c.verb] < (
                    1450 if c.trigger == 'lined' else INTERVAL.get(c.verb, 800)):
                continue
            if self.issued[c] and c.trigger == 'once':
                continue
            if (c.verb in ATTACKS and self.last_verb in ATTACKS and self.now - self.last_action < 4500 and
                    c.trigger not in ('focus', 'drag', 'marked', 'urgent')):
                continue
            if self.channelled and self.last_target >= 0 and self.now - self.last_action < 5600 and c.verb in ATTACKS:
                continue
            for q in self.targets(c):
                if not self.trigger(c, q):
                    continue
                d = self.rule_input(c, q)
                if d and self.allowed(d):
                    self.intent = c
                    self.subject = q['id'] if q else d.target if d.kind == 'shift' else -1
                    return d
        if self.p['invisible'] and self.now - self.casts['vanish'] >= 8400 and self.role in ('Phantom', 'PhantomEHR'):
            return Decision('appear')
        if self.p['shifted'] and self.now - self.casts['morph'] >= 15000 and not self.near:
            return Decision('revert')
