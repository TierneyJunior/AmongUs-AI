"""Role-specific discussion, legal meeting powers and local ballot preferences."""
from collections import Counter
import re

from private_classic import ROLES
from private_clues import ClueBook, TITLES
from private_memory import RED_NAMES
from private_social import Decision, color

CLAIM = re.compile(r"\b(?:i am|i'm|im|my role is|i was)\s+(?:a |the |an )?([a-z]{2,32}(?:[ -][a-z]{2,20}){0,3})\b", re.I)
NAMES = {n.lower(): n for n in ROLES if not n.endswith('EHR')}
SELECT = {'select', 'invite', 'mark', 'tether', 'predict', 'designate', 'negotiate', 'tax', 'reflect',
          'erase', 'cleanse', 'empower', 'recruit'}


class Council:
    """One instance per meeting and role. Commands and free speech never share a parser."""
    def __init__(self):
        self.used = set()
        self.first = -1
        self.voice_target = -1
        self.ability_issued = False
        self.allegations = Counter()
        self.identified = {}
        self.contacts = {}
        self.alive = []
        self.eligible = []
        self.fallen = []
        self.friends = set()
        self.targets = set()
        self.lead = self.trust = self.rival = -1
        self.confidence = 0.
        self.limit = 0
        self.review = None
        self.reviewed = set()
        self.clues = ClueBook()
        self.red_names = {}
        self.pack_seen = {}

    def record(self, action):
        self.used.add(action.kind)
        if action.kind == 'role_target':
            self.voice_target = action.target
        if action.kind in ('ability_vote', 'judge', 'meeting_select', 'role_compare', 'role_check'):
            self.review = action
        if action.kind in ('judge', 'meeting_select', 'ability_vote'):
            self.ability_issued = True
        if action.kind == 'role_swap':
            if self.first < 0:
                self.first = action.target
            else:
                self.used.add('swapped')

    def update(self, a):
        me = a.v['player']
        rows = [r for r in a.v['meeting']['players'] if not r['disconnected'] and r['id'] != me]
        self.contacts = {r['id']: color(r['color']) for r in rows}
        self.alive = [r['id'] for r in rows if not r['dead']]
        self.fallen = [r['id'] for r in rows if r['dead']]
        # The chat overlay can reset the formatted names a few seconds into
        # discussion. Remember only what this player saw in this meeting.
        # A red label is not a role or a vote recommendation.
        if a.v['dead']:
            self.red_names.clear()
        elif self.red_names or any(s.get('badge') == 'red-name' for s in a.signs.values()):
            counts = Counter(color(r['color']) for r in a.v['meeting']['players'] if not r['disconnected'])
            visible = {i: self.contacts[i] for i in self.alive
                       if self.contacts[i] and counts[self.contacts[i]] == 1}
            self.red_names = {i: shade for i, shade in self.red_names.items() if visible.get(i) == shade}
            for i, shade in visible.items():
                if i not in self.red_names and a.signs.get(i, {}).get('badge') == 'red-name':
                    self.red_names[i] = shade
                    a.language.decisions.stats['meeting_name_highlights'] += 1
        self.friends = {r['id'] for r in rows if r['ally']} | a.allies | a.partners
        # Meeting overlays can replace an earlier rendered name. Remember
        # only an unambiguous, personally seen pack cue for this discussion.
        # This informs reasoning. It grants no power and removes no ballot.
        if a.v['dead'] or a.objective.allegiance != 'jackal':
            self.pack_seen.clear()
        else:
            counts = Counter(color(r['color']) for r in a.v['meeting']['players'] if not r['disconnected'])
            seen = {}
            for i in self.alive:
                shade = self.contacts[i]
                if not shade or counts[shade] != 1:
                    continue
                sign = a.signs.get(i, {})
                title = sign.get('title', '').removesuffix('EHR')
                if title and title not in ('Jackal', 'Sidekick') or sign.get('badge') == 'rival':
                    continue
                if (i in a.allies and (title or sign.get('badge') == 'friendly') or
                        self.pack_seen.get(i) == shade):
                    seen[i] = shade
            self.pack_seen = seen
        a.debate.friends = frozenset(self.friends.union(self.pack_seen))
        a.debate.teammates = a.debate.friends.difference(a.partners)
        self.eligible = [i for i in self.alive if i not in self.friends]
        self.targets = a.marked.intersection(self.alive)
        self.allegations.clear()
        for claim in a.debate.current_claims:
            if claim.accuses and not claim.question and len(claim.names) == 1:
                self.allegations[claim.names[0]] += 1
        # Public verbal claims are hypotheses. Do not query a hidden assignment.
        for claim in a.book.claims:
            match = CLAIM.search(claim.text)
            if match and not claim.question:
                words = re.split('[ -]', match[1].lower())
                for length in range(len(words), 0, -1):
                    name = NAMES.get(''.join(words[:length]))
                    if name:
                        self.identified[claim.speaker] = name
                        break
        for i, sign in a.signs.items():
            if sign['title'] in ROLES:
                self.identified[i] = sign['title'].removesuffix('EHR')
        self.clues.remember(self, a)
        if self.review and self.review.target in self.alive and self.review not in self.reviewed:
            result = a.cues.intersection({'maybe-evil', 'maybe-crew', 'similar', 'different'})
            if result:
                self.reviewed.add(self.review)
                subject = self.review.target
                if 'maybe-evil' in result or 'different' in result and self.review.number in a.good:
                    a.book.suspicions[subject] += 1.2
                elif 'maybe-crew' in result or 'similar' in result and self.review.number in a.good:
                    a.book.trust[subject] += .8
        ranked = dict(a.debate.scores(a.v, a.objective.deceptive))
        weight = lambda i: ranked.get(i, a.suspicion(i))
        self.lead = max(self.eligible, key=weight, default=-1)
        self.confidence = weight(self.lead) if self.lead >= 0 else 0
        self.trust = min(self.alive, key=lambda i: (i not in self.friends, weight(i)), default=-1)
        self.rival = max(self.eligible, key=lambda i: (self.allegations[i], weight(i), -(i-me) % 15), default=-1)
        self.limit = a.details['ability_at']

    def quiz_answer(self, a):
        # The only options here were printed to this player. An unanswered
        # question eliminates them, so guess among shown choices if uncertain.
        topic = next((c[11:] for c in a.cues if c.startswith('quiz-topic-')), '')
        choices = {int(c[7]): c[9:] for c in a.cues if re.match(r'^choice-[0-7]-', c)}
        if not topic or len(choices) < 2:
            return
        b = a.book
        fact = {'mod': 'endlesshostroles', 'developer': 'gurge44', 'body': b.last_body,
                'first': b.first_deaths, 'fallen': b.deaths, 'meetings': a.meetings,
                'emergency': b.buttons, 'alarm': b.last_alarm, 'alarms': b.alarm_count}.get(topic)
        person = {'button': b.button_player, 'reporter': b.reporting_player, 'first-body': b.first_body}.get(topic)
        if person is not None and person >= 0:
            fact = 'id' + str(person)
        if topic.startswith('team-') and topic[5:] in TITLES:
            faction = TITLES[topic[5:]].faction
            fact = 'crewmate' if faction == 'crew' else faction
        expected = str(fact).lower() if fact is not None else ''
        matches = [i for i, value in choices.items() if value and value == expected]
        return Decision('role_quiz', number=a.rng.choice(matches or sorted(choices)))

    def special(self, a):
        meeting, role, me = a.policy.meeting, a.role, a.v['player']
        if self.limit > a.now or a.s.get('blocked') or 'daybreak' in a.cues:
            return
        if a.v['dead']:
            if a.p['role'] == 'Nemesis' and self.rival >= 0 and 'revenge' not in self.used:
                return Decision('revenge', self.rival)
            if 'ghost_message' in a.flags and 'messenger' not in self.used:
                return Decision('messenger')
            if 'medium' in a.cues and 'medium_answer' not in self.used:
                return Decision('medium_answer', number=int(bool(a.book.guesses)))
            return
        if (a.v['meeting']['can_speak'] and 'limited_chat' not in a.flags and
                a.details['chat_at'] <= a.now and not a.v['meeting']['own_vote']):
            if 'role_quiz' not in self.used:
                choice = self.quiz_answer(a)
                if choice:
                    return choice
            if role != 'Mathematician' and 'role_sum' not in self.used:
                for token in a.cues:
                    if re.fullmatch(r'sum-[0-9]{1,5}', token):
                        return Decision('role_sum', number=int(token[4:]))
        if not a.p['ability_ready'] or a.v['meeting']['own_vote']:
            return
        lead, rival, trust = self.lead, self.rival, self.trust
        if meeting == 'judge' and self.confidence >= 4 and a.s.get('overrule') and not self.ability_issued:
            return Decision('judge', lead)
        if meeting in SELECT and not self.ability_issued and a.has_charge and 'empty' not in a.cues:
            chosen = trust if meeting in ('cleanse', 'invite', 'tether') else lead
            if meeting in ('recruit', 'designate', 'tax'):
                chosen = rival
            if meeting == 'empower':
                if a.meetings % 2 == 0:
                    return
                chosen = me
            if chosen >= 0 and (meeting not in ('negotiate', 'erase') or a.hostile or self.confidence >= .9):
                if a.details['judge'] and chosen != me:
                    return Decision('judge', chosen)
                if a.details['select_meeting'] and chosen != me:
                    return Decision('meeting_select', chosen)
                if a.s.get('vote_select'):
                    return Decision('ability_vote', chosen)
        if ('limited_chat' in a.flags or a.details['chat_at'] > a.now or
                any(k.startswith('role_') for k in a.details['awaiting'])):
            return

        def once(kind, target=-1, number=0, text=''):
            if kind not in self.used:
                return Decision(kind, target, number, text)

        if 'negotiat' in a.cues and role != 'Negotiator' and 'role_penalty' not in self.used:
            return once('role_penalty')
        if 'reroll' in a.flags and a.meetings == 1 and not a.has_charge and 'role_reroll' not in self.used:
            return once('role_reroll')
        if meeting in ('guess', 'necro', 'inquire') or 'guess' in a.flags:
            for target in (self.fallen if meeting == 'necro' else self.eligible):
                title = self.identified.get(target, '')
                if not title:
                    continue
                if meeting == 'inquire' and a.has_charge:
                    return once('role_check', target, text=title)
                if meeting == 'inquire':
                    continue
                if (role == 'NiceGuesser' or a.objective.friendly) and a.suspicion(target) < 2.5:
                    continue
                # A name tint alone adds no corroboration to a verbal role claim.
                sign = a.signs.get(target)
                corroborated = sign and (sign.get('badge') != 'red-name' or sign['title'] or
                                         sign['marks'] or sign['clue'] or sign['designated'])
                if ('second_guess' not in a.flags and role not in ('Augur', 'NecroGuesser', 'Doomsayer') and
                        not corroborated and a.suspicion(target) < 1):
                    continue
                return once('role_guess', target, text=title)
        if meeting == 'compare_pair' and lead >= 0:
            other = next((i for i in self.alive if i != lead), -1)
            if other >= 0:
                return once('role_compare', lead, other)
        if meeting in ('execute', 'prosecute') and rival >= 0 and (a.hostile or self.confidence >= 3.8):
            return once('role_trial', rival if a.hostile else lead)
        if meeting == 'mark' and role == 'Markseeker' and lead >= 0:
            return once('role_mark', lead)
        if meeting in ('summon', 'imitate') and self.fallen:
            return once('role_' + meeting, max(self.fallen, key=a.book.trust.__getitem__))
        if meeting == 'math':
            return once('role_math', number=1 + (me + a.meetings) % 7)
        if meeting == 'note' and lead >= 0 and self.confidence > 0:
            return once('role_note', lead)
        if meeting == 'swap' and 'swapped' not in self.used and trust >= 0 and lead != trust and (
                self.confidence >= 1.8 and self.allegations[trust] or self.first >= 0):
            target = trust if self.first < 0 else lead
            if target != self.first and target >= 0:
                return Decision('role_swap', target)
        if meeting == 'decree' and 1 <= a.meetings <= 4:
            return once('role_decree', number=(4, 5, 3, 1)[a.meetings-1])
        if meeting == 'retribute' and lead >= 0 and a.previous_target in self.fallen:
            return once('role_retribute', lead)
        if meeting == 'jail' and a.previous_target in self.alive:
            return once('role_jail', a.previous_target)
        if meeting == 'assume' and rival >= 0:
            return once('role_assume', rival, min(len(self.alive), max(1, self.allegations[rival])))
        if meeting == 'daybreak' and a.meetings == 1:
            return once('role_day')
        if meeting == 'exorcise' and len(self.alive) >= 3:
            return once('role_silence')
        if meeting == 'fabricate':
            return once('role_fabricate')
        if meeting == 'forge' and rival >= 0:
            return once('role_forge', rival)
        if meeting == 'puppet' and a.p['charges'] >= 1 and a.language.decisions.enabled:
            if 'role_target' in self.used:
                return once('role_phrase', self.voice_target) if self.voice_target in self.eligible else None
            if rival >= 0:
                return once('role_target', rival)
        if meeting == 'recruit' and rival >= 0 and not self.ability_issued:
            return once('role_partner', rival)
        if meeting == 'choose' or role == 'Changeling':
            choices = ('Sheriff', 'Medic', 'Mayor', 'Engineer') if role == 'Pawn' else (
                'BountyHunter', 'Vampire', 'Impostor', 'Viper')
            return once('role_choose', text=choices[(a.meetings-1) % len(choices)])
        if meeting == 'deathnote':
            for target, word in a.clues.items():
                if target in self.eligible and '_' not in word:
                    return once('role_alias', target, text=word)

    def vote(self, a):
        meeting = a.policy.meeting
        flags = a.flags
        chosen = None
        if meeting == 'exile' and self.targets:
            chosen = min(self.targets)
        elif meeting == 'unmask':
            chosen = next((i for i in self.alive if i in a.danger), None)
        elif meeting == 'collect' or 'align' in flags:
            reference = next((i for i, sig in a.signs.items() if '⌆' in sig['marks']), None)
            claim = next((c for c in reversed(a.debate.current_claims) if c.speaker == reference and
                          c.accuses and len(c.names) == 1 and c.names[0] in self.eligible), None)
            chosen = claim.names[0] if claim else self.rival
        elif meeting in ('bloc', 'court', 'divert') or a.hostile and a.objective.deceptive:
            if 'betray' in flags and self.friends:
                chosen = next((i for i in self.alive if i in self.friends and i not in a.partners), None)
            if chosen is None and (self.allegations[self.rival] or len(self.alive) <= 4 or meeting == 'court'):
                chosen = self.rival
        elif meeting == 'provoke' and (a.role == 'Jester' or a.finished):
            chosen = a.v['player']
        elif meeting == 'dictate':
            chosen = self.lead if self.confidence >= 3.8 else 253
        elif meeting in ('weighted', 'accuse', 'shortlist', 'reveal') or 'weighted' in flags:
            if self.confidence >= (1.3 if 'weak' not in flags else 2.2):
                chosen = self.lead
        elif meeting in ('select', 'tether', 'tax', 'negotiate', 'reflect', 'invite', 'designate', 'predict',
                         'erase', 'cleanse', 'mark') and not self.ability_issued and (a.s.get('hooks', 0) & 256):
            if self.confidence >= 1.35 or a.hostile:
                chosen = self.lead
        if chosen in a.partners:
            chosen = None
        if (chosen is None or chosen == -1) and a.partners and self.confidence < 1.4:
            chosen = 253
        if (chosen is None or chosen == -1) and 'must_vote' in flags:
            chosen = self.lead if self.lead >= 0 else 253
        if chosen == 253 and not a.v['meeting']['can_skip']:
            chosen = self.lead if 'must_vote' in flags else None
        if chosen is not None and (chosen == 253 or chosen in self.alive or chosen == a.v['player']):
            return Decision('vote', chosen)

    def observations(self, a):
        """Own role display and personal interpretation, never a proposed sentence."""
        if a.v['dead']:
            return ()
        notes = list(self.clues.notes[:2])
        if self.red_names:
            notes.insert(0, RED_NAMES + ', '.join(sorted(self.red_names.values())))
        if a.policy.meeting == 'exile' and self.targets:
            rival = self.contacts.get(min(self.targets))
            if rival:
                notes.insert(0, 'marked rival: ' + rival)
        for target in a.partners:
            if self.allegations[target] and target in self.contacts:
                notes.append('partner facing accusations: ' + self.contacts[target])
        if not a.objective.deceptive:
            notes.extend(a.advisory(self.alive, self.contacts))
            if self.lead in self.contacts and self.confidence >= 3.5 and self.lead in a.danger:
                notes.append('personal danger alert: ' + self.contacts[self.lead])
            if a.policy.meeting == 'defend' and self.trust in self.contacts and a.book.trust[self.trust] > .4:
                notes.append('consistent account, not proof: ' + self.contacts[self.trust])
        return tuple(notes[:3])
