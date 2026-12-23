"""Per-recipient Classic memory, challenge handling, conversation and ballots."""
from __future__ import annotations

from collections import Counter, deque
from dataclasses import dataclass
from math import hypot
import random
import re

from meeting_ai import choice_has_observed_support
from social_reasoning import public_meeting
from private_language import LanguageDesk
from private_memory import COLORS, SHORT, PersonalMemory, alarm_name
from private_destinations import JUNCTIONS, PASSAGES, nearby_passage
from private_deliberation import Deliberation
from private_voice import ROLE_TEXT

ROOMS = ('Hallway', 'Storage', 'Cafeteria', 'Reactor', 'Upper Engine', 'Navigation',
         'Admin', 'Electrical', 'O2', 'Shields', 'MedBay', 'Security', 'Weapons',
         'Lower Engine', 'Comms')
ALIASES = {'Nav': 'Navigation', 'LifeSupp': 'O2', 'MedBay': 'MedBay', 'UpperEngine': 'Upper Engine',
           'LowerEngine': 'Lower Engine', 'Hallway': 'the hall'}
PLACES = {**{room.lower(): room for room in ROOMS}, **SHORT, 'the hall': 'the hall', 'hallway': 'the hall'}
for passage in JUNCTIONS.values():
    PLACES[passage.casefold()] = PLACES[passage[4:].casefold()] = passage
PLACE = re.compile(r'\b(?:' + '|'.join(map(re.escape, sorted(PLACES, key=len, reverse=True))) + r')\b', re.I)
ROUTE_WORDS = {'from', 'went', 'past', 'before', 'then', 'towards', 'left', 'via', 'earlier'}
QUESTION = re.compile(r'\?|(?:^|[.!]\s*|,\s*)'
                      r'(?:where|who|why|when|what|which|how|alibi|explain)\b|'
                      r'\b(?:did|can|could|have|were|are|do)\s+(?:you|u|anyone|we)\b')
VOTE_QUESTION = re.compile(r'\b(?:who|why|reason|evidence|proof|which|suspect)\b.*'
                           r'\b(?:vot\w*|sus\w*|skip|accus\w*|lying)\b|'
                           r'\b(?:evidence|proof|why skip|why me|suspects?)\b', re.I)
ACCOUNT = re.compile(r"\b(?:i (?:was|am|went|came|ran|walked|left|passed|did (?:tasks?|wires)|fixed|got to)|"
                     r"i'm|im|my (?:route|path|task|alibi))\b", re.I)
COLOR_WORDS = {c.lower() for c in COLORS}
ADDRESS = re.compile(r'\b(?:ehrai\d{2}|' + '|'.join(sorted(COLOR_WORDS)) + r')\b', re.I)
ACCUSATION = re.compile(r'\b(sus|suspicious|kill(?:ed|er)?|vent(?:ed)?|lying|vote|imp(?:ost[eo]r)?|fake|lied|chased)\b')
SUSPECT = re.compile(r'(?:^|[.!]\s*)i (?:suspect|would vote for|am voting for) ([a-z]+)[.!]?\s*$')
NEGATIVE = re.compile(r"\b(no|not|never|wasnt|wasn't|didn't|dont|don't|isn't|clear|safe)\b")
CONFLICT = re.compile(r'([a-z]+), I saw you near ([A-Za-z0-9 ]+)\. When did you '
                      r'(?:reach|get to|enter|arrive at) ([A-Za-z0-9 ]+)\?', re.I)
AT_BODY = re.compile(r"^i (?:just )?saw ([a-z]+) (?:standing )?(?:over|on|by|near|beside|next to) "
                     r"(?:the |a |([a-z]+)['’]s )body (?:in|at|by|near) ([a-z0-9 ]+)(?:[.!]|$)", re.I)
KILL_QUESTION = re.compile(r'\b(?:(?:anyone|someone|anybody) (?:actually )?see|who saw) '
                           r'(?:it|the (?:hit|kill))\b', re.I)
ALARM_TIME = re.compile(r'\b(?:went (?:out|off|down)|got (?:called|cut)|cut out|first noticed|'
                        r'was called|alarm|sabo(?:tage)?|meltdown|during|lost (?:lights|comms))\b', re.I)


def location(text):
    """A quoted room or a later sighting is not the speaker's own alibi."""
    first = PLACE.search(text)
    if not first:
        return '', False
    for sentence in re.split(r'[.!?]', text):
        # A speaker can affirm who they were with and then deny anyone
        # else was there. Keep only the affirmative part of that account.
        sentence = re.split(r',\s*(?:no one|nobody) else\b', sentence, maxsplit=1, flags=re.I)[0]
        account = ACCOUNT.search(sentence)
        if not account or NEGATIVE.search(sentence) or '"' in sentence:
            continue
        # A position during a sabotage need not be the last room they visited.
        if ALARM_TIME.search(sentence) and alarm_name(sentence):
            continue
        tail = sentence[account.end():]
        rooms = PLACE.findall(tail)
        if not rooms:
            continue
        if re.search(r'\b(?:towards?|to|then|ended up|and was|and went)\b', tail) and len(rooms) > 1:
            return PLACES[rooms[-1].lower()], True
        return PLACES[rooms[0].lower()], True
    return PLACES[first[0].lower()], False


@dataclass(frozen=True)
class Decision:
    kind: str
    target: int = -1
    number: int = 0
    text: str = ''


@dataclass(frozen=True)
class Seen:
    player: int
    color: int
    room: str
    tick: int
    distance: float
    x: float
    y: float


@dataclass(frozen=True)
class Claim:
    speaker: int
    tick: int
    room: str
    names: tuple[int, ...]
    accuses: bool
    question: bool
    text: str
    account: bool = False


def color(code):
    return COLORS[code] if type(code) is int and 0 <= code < len(COLORS) else ''


def room_name(area):
    return ALIASES.get(area, area if area in ROOMS else 'the hall')


def tokens(text):
    return set(re.findall(r'[a-z0-9]+', text.lower()))


class Notebook:
    """Exactly one actor and round. Only compare things this actor could see or hear."""
    def __init__(self, key):
        self.key = key
        self.memory = PersonalMemory()
        self.rooms = deque(maxlen=14)
        self.seen: dict[int, Seen] = {}
        self.claims = deque(maxlen=48)
        self.guesses = Counter()
        # What I actually posted, never a second source of evidence.
        self.stories = deque(maxlen=6)
        self.bodies = {}
        self.associations = {}
        self.report = None
        self.last_line = 0
        self.room = 'the hall'
        self.last_tick = 0
        self.audience = None
        self.trust = Counter()
        self.suspicions = Counter()
        self.compared = set()
        self.last_kill = 0
        self.last_resume = 0
        self.last_work = None
        self.no_report_until = 0
        self.last_alarm = ''
        self.active_alarms = set()
        self.alarm_count = 0
        self.buttons = 0
        self.button_player = self.reporting_player = self.first_body = None
        self.last_body = ''
        self.previous_fallen = set()
        self.new_fallen = set()
        self.deaths = 0
        self.first_deaths = None

    def discussion(self, m):
        """Remember each public meeting once. Never read other people's ballots."""
        rows = [r for r in m['players'] if not r['disconnected']]
        caller = next((color(r['color']) for r in rows if r['reporter']), '')
        self.memory.begin_meeting(caller, m['emergency'])
        fallen = {r['id'] for r in rows if r['dead']}
        new = fallen - self.previous_fallen
        # Only a change in the public roster. An ejection or multiple
        # deaths can make the reporter's actual find ambiguous.
        self.new_fallen = new
        self.previous_fallen = fallen
        self.deaths = len(new)
        if self.first_deaths is None:
            self.first_deaths = self.deaths
        reporter = next((r['id'] for r in rows if r['reporter']), None)
        if m['emergency']:
            self.buttons += 1
            self.button_player = reporter
        else:
            self.reporting_player = reporter
            body = self.report[2] if self.report else ''
            possible = [r for r in rows if r['id'] in new and color(r['color']) and
                        (not body or color(r['color']) == body)]
            self.last_body = color(possible[0]['color']) if len(possible) == 1 else body
            if self.first_body is None:
                self.first_body = possible[0]['id'] if len(possible) == 1 else -1

    def observe(self, v):
        tick = v['tick']
        if tick <= self.last_tick or v['meeting'] or v['dead']:
            return
        if self.memory.meeting and not self.memory.last:
            # Keep past testimony in the notebook. A previous encounter
            # cannot become a current alibi on a very fast second report.
            self.seen.clear()
            self.rooms.clear()
            self.report = None
            self.last_resume = tick
            self.last_work = None
        self.last_tick = tick
        alarms = {a['system'] for a in v.get('alarms', ())}
        for system in sorted(alarms - self.active_alarms):
            self.last_alarm = {3: 'reactor', 7: 'electrical', 8: 'lifesupp', 14: 'comms'}.get(system, '')
            self.alarm_count += 1
        self.active_alarms = alarms
        room = room_name(v['area'])
        if v['area'] == 'Hallway':
            room = nearby_passage(v.get('x'), v.get('y'))
        self.memory.observe(v, room, color)
        self.room = room
        if not self.rooms or self.rooms[-1][1] != self.room:
            self.rooms.append((tick, self.room))
        for other in v['nearby']:
            actor = other['id']
            if actor < 0 or not color(other['color']) or not other.get('visible', True):
                continue
            self.seen[actor] = Seen(actor, other['color'], self.room, tick,
                                    other['distance'], other['x'], other['y'])
        for body in v['bodies']:
            pos = body['color'], round(body['x'], 1), round(body['y'], 1)
            if pos in self.bodies:
                continue
            self.bodies[pos] = (tick, self.room)
            self.report = (tick, self.room, color(body['color']))
            shade = color(body['color']) or 'unidentified'
            self.memory.events.append((tick, f'{shade} body by {self.room}'))
            victim = next((s for s in self.seen.values() if s.color == body['color'] and tick-s.tick < 2500), None)
            nearby = []
            for obs in self.seen.values():
                if obs.color == body['color'] or tick - obs.tick > 6000:
                    continue
                gap = hypot(obs.x - body['x'], obs.y - body['y'])
                if gap > 3:
                    continue
                nearby.append((obs, gap))
            # In a crowd, proximity alone can't distinguish the attacker from
            # bystanders. In particular the first seat is often the host.
            close = sum(gap < 2 and tick - obs.tick < 2500 for obs, gap in nearby)
            for obs, gap in nearby:
                score = max(.3, 1.2 - .28 * gap)
                if victim and gap < 2 and tick - obs.tick < 2500:
                    score += 1.3 if close == 1 else .25
                self.guesses[obs.player] += score
                self.associations[obs.player] = self.room

    def recent(self, tick, *, alive=None):
        return sorted((s for s in self.seen.values() if tick - s.tick < 27500 and
                       (alive is None or s.player in alive)), key=lambda x: (-x.tick, x.distance))

    def hear(self, line, v):
        if line['sequence'] <= self.last_line or v['dead']:
            return None
        self.last_line = line['sequence']
        players = v['meeting']['players']
        speaker = line['player']
        source = next((p for p in players if p['id'] == speaker and
                       not p['disconnected'] and not p['dead']), None)
        if source is None or speaker == v['player']:
            return None
        content = line['text']
        self.memory.public(color(source['color']), content)
        words = tokens(content)
        names = tuple(p['id'] for p in players if not p['disconnected'] and color(p['color']).lower() in words)
        located, account = location(content)
        low = content.lower()
        # Allow "Blue where were you" without punctuation. Embedded phrases
        # like "I cannot say who did it" do not ask the reporter a question.
        address = ADDRESS.match(low)
        question = bool(QUESTION.search(low) or address and QUESTION.search(low[address.end():].lstrip()))
        accuses = bool(ACCUSATION.search(low) and not NEGATIVE.search(low) and
                       not (question and (KILL_QUESTION.search(content) or VOTE_QUESTION.search(content))))
        if question and account:
            # A room in a question is not an alibi. Keep a distinct first
            # person statement alongside a follow-up in the same bubble.
            statements = [sentence for sentence in re.findall(r'[^.!?]+(?:[.!]|$)', content)
                          if not QUESTION.search(sentence.lower().strip())]
            asserted, account = location(' '.join(statements))
            if account:
                located = asserted
        # In a longer explanation, the person explicitly accused may be
        # different from the victim or a witness named in the first sentence.
        direct = SUSPECT.search(low)
        if direct and not question and not NEGATIVE.search(low):
            choice = tuple(p['id'] for p in players if not p['dead'] and not p['disconnected']
                           and color(p['color']).lower() == direct[1])
            if len(choice) == 1 and choice[0] != speaker:
                names, accuses = choice, True
        claim = Claim(speaker, v['tick'], located, names, accuses, question, content, account)
        seen = self.seen.get(speaker)
        if (claim.account and seen and color(seen.color) == color(source['color']) and
                seen.room not in PASSAGES and located not in PASSAGES and 0 <= self.last_tick - seen.tick < 2200
                and not words.intersection(ROUTE_WORDS) and speaker not in self.compared):
            # One sighting cannot turn repeated chat into independent evidence.
            # A weak social signal must never erase a stronger personal clue.
            self.compared.add(speaker)
            if located == seen.room:
                if self.trust[speaker] < 1.5:
                    self.trust[speaker] = min(1.5, self.trust[speaker] + .55)
            elif self.suspicions[speaker] < 1.8:
                self.suspicions[speaker] = min(1.8, self.suspicions[speaker] + .8)
        self.claims.append(claim)
        return claim


class DebateMind:
    def __init__(self, book: Notebook, language: LanguageDesk, rng: random.Random):
        self.book = book
        self.language = language
        self.rng = rng
        self.key = None
        self.speaking_since = None
        self.vote_time = self.talk_after = 0.
        self.spoken = 0
        self.sent_vote = False
        self.confirmed_vote = ''
        self.planning = False
        self.next_plan = None
        self.earlier_plan = self.current_plan = ''
        self.said = set()
        self.recent_wording = deque(maxlen=6)
        self.current_claims = []
        self.friends = frozenset()
        self.teammates = frozenset()
        self.names = {}
        self.reporter = -1
        self.metrics = Counter()
        self.topic = ''
        self.strategy = ''
        self.model = None
        self.source = 'local'

    def same_color(self, sighting):
        return bool(color(sighting.color)) and self.names.get(sighting.player) == color(sighting.color)

    def retire(self, slot):
        self.language.cancel(slot)
        self.next_plan = None
        self.key = None

    def _start(self, frame, deceptive, now):
        if self.model:
            self.model.reset()
        v = frame['view']
        players = v['meeting']['players']
        self.key = frame['owner'], frame['round'], v['life']
        self.names = {p['id']: color(p['color']) for p in players}
        self.reporter = next((p['id'] for p in players if p['reporter']), -1)
        self.speaking_since = None
        self.topic = ''
        self.vote_time = 0.
        self.talk_after = now + self.rng.uniform(.7, 1.6)
        self.spoken = 0
        self.sent_vote = False
        self.confirmed_vote = ''
        self.said.clear()
        self.current_claims.clear()
        self.book.compared.clear()
        self.book.bodies.clear()
        # No code-authored cover story. The actor knows its own route and actions.

    def _disputes(self, v):
        """Only compare claims in the public conversation this player received."""
        accounts = {}
        seen = set()
        reported = {}
        for c in self.current_claims:
            if c.account and c.room not in PASSAGES and not tokens(c.text).intersection(ROUTE_WORDS):
                accounts[c.speaker] = c.room
            if c.speaker == self.reporter and not v['meeting']['emergency']:
                # "I saw Lime over Banana's body in Cafeteria. Lime, why
                # didn't you report?" names two players. Only the first is
                # being challenged. Require public support for both colors.
                match = AT_BODY.match(c.text.strip())
                if match:
                    rows = v['meeting']['players']
                    dead = {color(p['color']).lower() for p in rows if p['dead']}
                    target = [p['id'] for p in rows if not p['dead'] and not p['disconnected']
                              and color(p['color']).lower() == match[1].lower()]
                    place = PLACES.get(match[3].lower().strip())
                    if (len(target) == 1 and place and dead and (not match[2] or match[2].lower() in dead)
                            and target[0] != c.speaker):
                        reported.setdefault(target[0], place)
            if len(c.names) != 1 or not c.question:
                continue
            subject = c.names[0]
            if v['player'] in (c.speaker, subject) or subject == c.speaker or (c.speaker, subject) in seen:
                continue
            match = CONFLICT.fullmatch(c.text)
            if not match or match[1].casefold() != self.names.get(subject, '').casefold():
                continue
            old, new = (PLACES.get(match[n].lower()) for n in (2, 3))
            if not old or not new or old in PASSAGES or new in PASSAGES or new == old or accounts.get(subject) != new:
                continue
            sight = self.book.seen.get(subject)
            if sight and self.book.last_tick - sight.tick < 2200 and sight.room == new:
                continue
            seen.add((c.speaker, subject))
            yield c.speaker, subject, old, new
        # A different alibi is one disputed route, never a witnessed kill.
        for subject, old in reported.items():
            new = accounts.get(subject)
            if not new or old == new or v['player'] in (self.reporter, subject) or (self.reporter, subject) in seen:
                continue
            sight = self.book.seen.get(subject)
            if sight and self.book.last_tick - sight.tick < 2200 and sight.room == new:
                continue
            yield self.reporter, subject, old, new

    def scores(self, v, deceptive=False):
        me = v['player']
        alive = {p['id'] for p in v['meeting']['players'] if not p['dead'] and
                 not p['disconnected'] and not p['ally'] and p['id'] != me and p['id'] not in self.friends}
        weights = {i: self.book.guesses[i] + self.book.suspicions[i] - self.book.trust[i] for i in alive}
        disputed = Counter()
        for witness, subject, _, _ in self._disputes(v):
            if subject in weights:
                # A disagreement is a lead, even several are insufficient to
                # vote without other evidence. An alibi is not a conviction.
                disputed[subject] += .2 if self.book.suspicions[witness] >= 1. else .45
        for subject, signal in disputed.items():
            weights[subject] += min(.8, signal)
        sources = set()
        for claim in self.current_claims:
            if claim.accuses and not claim.question and len(claim.names) == 1:
                suspect = claim.names[0]
                pair = (claim.speaker, suspect)
                if pair in sources or suspect not in weights or suspect == claim.speaker:
                    continue
                sources.add(pair)
                weights[suspect] += max(.15, .85 + .4 * self.book.trust[claim.speaker])
            if deceptive and me in claim.names and claim.accuses and claim.speaker in weights:
                weights[claim.speaker] += 1.1
        return sorted(weights.items(), key=lambda item: (-item[1], (item[0] - me) % 15))

    def _vote(self, frame, deceptive):
        v = frame['view']
        meeting = v['meeting']
        raw = {'self': {'alive': not v['dead']}, 'meeting': {'active': True, 'phase': 'voting',
               'localPlayerId': v['player'], 'players': [
                   {'playerId': row['id'], 'name': self.names[row['id']], 'nameVisibility': 'observed',
                    'alive': not row['dead'], 'eligible': not row['dead'] and not row['disconnected']}
                   for row in meeting['players']]}}
        context = {'meeting': public_meeting(raw), 'observedMeetingChat': [
            {'senderId': c.speaker, 'text': c.text} for c in self.current_claims],
            'rememberedPlayers': [{'id': s.player, 'lastSeenRoom': s.room} for s in self.book.seen.values()]}
        ranking = self.scores(v, deceptive)
        if ranking:
            suspect, score = ranking[0]
            if score >= (1.0 if deceptive else 1.65) and choice_has_observed_support(f'player:{suspect}', context):
                return Decision('vote', suspect)
        if meeting['can_skip']:
            return Decision('vote', 253)
        return None

    @staticmethod
    def _wording(line):
        # A hallway changes the preposition, not the phrasing of a question.
        line = ADDRESS.sub('@', PLACE.sub('#', line.casefold()))
        return re.sub(r'\b(?:over )?(?:in|by|near|at|around) (?:the )?#', '#', line)

    def turn(self, frame, *, deceptive=False, role_vote=None, silent=False, special=None, notes=(),
             strategy=''):
        v = frame['view']
        m = v.get('meeting')
        slot = frame['slot']
        now = self.language.clock()
        if not m or v['dead'] or frame['paused'] or not frame['owned']:
            self.retire(slot)
            return None
        if self.key != (frame['owner'], frame['round'], v['life']):
            self.retire(slot)
            self._start(frame, deceptive, now)
        self.strategy = strategy
        self.notes = notes
        self.source = 'local'
        modeling = self.language.decisions.enabled
        if modeling and self.model is None:
            self.model = Deliberation(self.rng)
        if m['can_speak'] and self.speaking_since is None:
            # The report animation can outlast the whole opening stagger.
            # Start the clock on this guest's first actual chance to speak.
            self.speaking_since = now
            players = m['players']
            self.names = {p['id']: color(p['color']) for p in players}
            self.reporter = next((p['id'] for p in players if p['reporter']), -1)
            delay = self.rng.uniform(.35, 1.45)
            self.talk_after = max(self.talk_after, now + delay)
        # The optional host clock keeps ordinary guest ballots for the
        # silent phase. Role buttons retain the game's actual permissions.
        phase = m.get('ballot_phase', 0)
        if m['can_vote'] and phase != 1 and self.vote_time == 0:
            if phase == 2:
                # Discussion already finished. Admit independent requests
                # promptly, without assigning a voting order.
                duration = self.rng.uniform(.4, 1.7)
            elif modeling:
                size = sum(not p['dead'] and not p['disconnected'] for p in m['players'])
                # Allow time for other accounts before committing. Larger
                # groups need both a longer discussion and more time on the
                # shared worker. Short votes compress the whole range.
                reserve = 4. + 1.8 * size
                slow = self.language.decisions.seconds > 6.
                window = 19. + 4.8 * size if slow else 14. + 3.3 * size
                last = max(.25, min(window, m['seconds_left'] - reserve))
                duration = self.rng.uniform(min(18. if slow else 12., .35 * last), last)
            else:
                duration = self.rng.uniform(12, 22)
            self.vote_time = now + max(.05, min(duration, m['seconds_left'] - 2.8))
        for line in frame['speech']:
            claim = self.book.hear(line, v)
            if not claim:
                continue
            self.current_claims.append(claim)
            del self.current_claims[:-36]
            self.metrics['heard'] += 1
            if silent or not m['can_speak'] or m['seconds_left'] < 2.4:
                continue
            if modeling:
                # A line belongs to the whole meeting. No private addressee
                # is inferred, and nobody loses a turn because of a name.
                self.model.hear(claim, now, me=v['player'])
        role_message = special if special and special.kind in ROLE_TEXT else None
        if role_message:
            # This is an opportunity for original speech. Without a model
            # it expires silently, never as a blank or hardcoded command.
            special = None
        if modeling:
            # Enforce game permissions in the normal client. Within them,
            # the model controls participation, response intent and ballot.
            if special and not self.sent_vote and not m['own_vote']:
                command = special.kind.startswith('role_')
                if ((command and m['can_speak'] or not command and m['can_vote']) and
                        m['seconds_left'] > (1.5 if special.kind == 'role_quiz' else 6)):
                    return special
            decision = self.model.turn(self, frame, now, deceptive, silent, role_vote, role_message)
            if not decision:
                return
            self.source = self.model.choice_source
            if decision.intent == 'vote':
                self.sent_vote = True
                return Decision('vote', decision.target)
            if decision.intent in ROLE_TEXT:
                return Decision(decision.intent, decision.target, text=decision.text)
            self.topic = decision.intent
            self.metrics['answered'] += int(decision.intent == 'answer')
            return self._say(decision.text, now)
        # Missing or late model output means silence. Local tactics and
        # legal ballots remain available even if Ollama is offline.
        if special and not self.sent_vote and not m['own_vote']:
            command = special.kind.startswith('role_')
            if ((command and m['can_speak'] or not command and m['can_vote']) and
                    m['seconds_left'] > (1.5 if special.kind == 'role_quiz' else 6)):
                return special
        if (m['can_vote'] and phase != 1 and not self.sent_vote and not m['own_vote'] and
                (m['seconds_left'] <= 3.1 or now >= self.vote_time)):
            candidate = role_vote or self._vote(frame, deceptive)
            if candidate:
                self.sent_vote = True
                return candidate
        return None

    def _say(self, line, now):
        self.metrics['spoken'] += 1
        self.spoken += 1
        self.said.add(line.lower())
        self.recent_wording.append(self._wording(line))
        self.talk_after = now + 3.8
        return Decision('chat', text=line)
