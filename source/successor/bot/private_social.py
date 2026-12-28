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
from private_memory import ALARM_TOPIC, COLORS, HANDLE, SHORT, PersonalMemory, room_text
import private_maps as maps
from private_destinations import JUNCTIONS, nearby_passage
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
                      r'(?:where|who|why|when|what|which|how|alibi|explain|wbu|hbu|wdym|thoughts|any proof)\b|'
                      r'\b(?:did|can|could|have|were|are|do)\s+(?:you|u|anyone|we)\b')
VOTE_QUESTION = re.compile(r'\b(?:who|why|reason|evidence|proof|which|suspect)\b.*'
                           r'\b(?:vot\w*|sus\w*|skip|accus\w*|lying)\b|'
                           r'\b(?:evidence|proof|why skip|why me|suspects?)\b', re.I)
ACCOUNT = re.compile(r"\b(?:i (?:was|am|went|came|ran|walked|left|passed|did (?:tasks?|wires)|fixed|got to)|"
                     r"i'm|im|my (?:route|path|task|alibi))\b", re.I)
COLOR_WORDS = {c.lower() for c in COLORS}
ADDRESS = re.compile(r'^(?:(?:hey|yo|but|so|wait|ok|nah)[, ]+)?(?:ehrai\d{2}|' + '|'.join(sorted(COLOR_WORDS)) + r')\b', re.I)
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


MEET_UP = re.compile(r"\b(?:meet (?:up|me|us|at|in|near|by|there)|(?:join|follow|watch|come with) (?:me|us)|"
                     r"let'?s (?:go|meet|check|head|stay|stick|group)|come (?:scan|watch|meet|to)|"
                     r"(?:anyone|anybody|wanna) (?:want to |wanna )?(?:join|meet|watch|pair|come))\b")
RETRACT = re.compile(r"\b(?:nvm|never ?mind|cancel(?:led)?|forget it|changed my mind|scratch that|instead)\b")


# Keep the place as a topic when someone is talking about a destination,
# another person's story or a sighting. Don't score it as their whereabouts.
_OTHER_PLACE = re.compile(
    r"\b(?:on (?:my|the) way|head(?:ed|ing)|going|walking|running|moving|leaving for|about to|"
    r"plan(?:ning)?|want(?:ed)? to|gonna|trying to|looking (?:for|at)|following|"
    r"said|told|saying|claim(?:ed|ing)?|heard|saw|watching|says)\b", re.I)


def map_vocabulary(field):
    """One round's public room names, independent of other notebooks."""
    if not field or field.get('skeld'):
        return PLACES, PLACE, frozenset(ROOMS[1:])
    names = [maps.label(p) for p in field.get('places', ()) if 64 <= p['id'] < 104]
    names = [s for s in names if re.fullmatch(r'[A-Za-z][A-Za-z0-9 ]{0,47}', s)]
    # A shared label can't identify which panel or end of a hall they meant.
    counts = Counter(s.lower() for s in names)
    singles = {s.lower(): s for s in names if counts[s.lower()] == 1}
    specific = frozenset(s for s in singles.values() if s not in ('Hallway', 'Outside'))
    for short, full in {**SHORT, 'comms': 'Communications', 'comm': 'Communications',
                        'med bay': 'MedBay', 'specimen': 'Specimen Room'}.items():
        if full in specific and short not in counts:
            singles[short] = full
    # Don't reinterpret "upper" on a two-deck ship as Upper Engine.
    singles.setdefault('hallway', 'the hall')
    singles.setdefault('the hall', 'the hall')
    pattern = re.compile(r'\b(?:' + '|'.join(map(re.escape, sorted(singles, key=len, reverse=True))) + r')\b', re.I)
    return singles, pattern, specific


def location(text, places=PLACES, pattern=PLACE):
    """A quoted room or a later sighting is not the speaker's own alibi."""
    text = room_text(text)
    first = pattern.search(text)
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
        if ALARM_TIME.search(sentence) and ALARM_TOPIC.search(sentence):
            continue
        tail = sentence[account.end():]
        # "I was at Admin, heading for Storage" supports only the first
        # part. "I'm heading for Storage" is not an alibi at all.
        tail = _OTHER_PLACE.split(tail, maxsplit=1)[0]
        rooms = pattern.findall(tail)
        if not rooms:
            continue
        if re.search(r'\b(?:towards?|to|then|ended up|and was|and went)\b', tail) and len(rooms) > 1:
            return places[rooms[-1].lower()], True
        return places[rooms[0].lower()], True
    return places[first[0].lower()], False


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
    spoken_as: str = ''


def color(code):
    return COLORS[code] if type(code) is int and 0 <= code < len(COLORS) else ''


def room_name(area):
    return ALIASES.get(area, area if area in ROOMS else 'the hall')


def sighting_room(v, marker, fallback):
    """Use the visible spot across a doorway, independent of my side of it."""
    place = marker.get('place')
    field = v.get('field')
    if type(place) is not int or place < 0 or not field:
        return fallback
    if place == 0:
        if field.get('skeld'):
            return nearby_passage(marker.get('x'), marker.get('y'))
        return maps.current_room(dict(field=field, area='Hallway', y=marker['y'])) or fallback
    if 64 <= place < 104:
        point = next((p for p in field['places'] if p['id'] == place), None)
        if point:
            return room_name(point['name']) if field.get('skeld') else maps.label(point)
    return fallback


def tokens(text):
    return set(re.findall(r'[a-z0-9]+', text.lower()))


class Notebook:
    """Exactly one actor and round. Only compare things this actor could see or hear."""
    def __init__(self, key):
        self.key = key
        self.memory = PersonalMemory()
        self.field = None
        self.places, self.pattern, self.specific = map_vocabulary(None)
        self.rooms = deque(maxlen=14)
        self.seen: dict[int, Seen] = {}
        self.claims = deque(maxlen=48)
        self.invitation = self.visit = None
        self.guesses = Counter()
        # What I actually posted, never a second source of evidence.
        self.stories = deque(maxlen=6)
        self.bodies = {}
        self.associations = {}
        self.earlier_at_scene = {}
        self.last_pair = None
        self.proximity = {}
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
        # Own confirmed completions survive a repair or meeting, but never a
        # new notebook. Store no roster, command text or other players' jobs.
        self.completed_tasks = deque(maxlen=4)
        self.in_progress = ''
        self.interrupted_walk = ''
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

    def task_recall(self, question):
        candidates = []
        terms = set(re.findall(r'[a-z]{3,}', question.casefold()))
        for tick, place, name in reversed(self.completed_tasks):
            if tick > self.last_tick:
                continue
            detail = name + (' in ' + place if place else '')
            match = bool(terms.intersection(re.findall(r'[a-z]{3,}', detail.casefold())))
            before = tick < self.last_resume
            candidates.append((match, detail + (' before a previous meeting' if before else ' since last meeting'
                if self.last_resume else ' before this meeting')))
        # Prefer the job being asked about. Preserve recency within ties.
        items = [detail for _, detail in sorted(candidates, key=lambda row: not row[0])]
        return list(dict.fromkeys(items))[:2] or ['none I remember finishing']

    def _forget_proximity(self, actor):
        # The observation in PersonalMemory remains in the original suit.
        # Only withdraw the part of the current hunch based on this body.
        _, score = self.proximity.pop(actor)
        self.associations.pop(actor, None)
        self.earlier_at_scene.pop(actor, None)
        if self.last_pair and actor in self.last_pair[:2]:
            self.last_pair = None
        other = self.guesses[actor] - score
        if other > .00001:
            self.guesses[actor] = other
        else:
            self.guesses.pop(actor, None)

    def discussion(self, m):
        """Remember each public meeting once. Never read other people's ballots."""
        rows = [r for r in m['players'] if not r['disconnected']]
        # Someone may look different at the ballot or share a color.
        # The underlying participant number is never evidence of identity.
        suits = {r['id']: color(r['color']) for r in rows}
        distinct = Counter(suits.values())
        for actor, (shade, _) in tuple(self.proximity.items()):
            if suits.get(actor) != shade or distinct[shade] != 1:
                self._forget_proximity(actor)
        self.proximity.clear()
        if self.last_pair:
            victim, other, shade, companion = self.last_pair
            if (suits.get(victim) != shade or suits.get(other) != companion or
                    distinct[shade] != 1 or distinct[companion] != 1 or
                    not any(r['id'] == victim and r['dead'] for r in rows) or
                    not any(r['id'] == other and not r['dead'] for r in rows)):
                self.last_pair = None
        caller = next((color(r['color']) for r in rows if r['reporter']), '')
        self.memory.begin_meeting(caller, m['emergency'])
        self.invitation = None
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
            self.associations.clear()
            self.earlier_at_scene.clear()
            self.last_pair = None
            self.rooms.clear()
            self.report = None
            self.last_resume = tick
            self.last_work = None
        # Only keep the immediately preceding view for a newly visible
        # body. Seen records are snapshots, never live player objects.
        prior_frame = ()
        if v['bodies'] and 0 < tick - self.last_tick <= 850 and not v.get('in_vent'):
            prior_frame = tuple(s for s in self.seen.values() if s.tick == self.last_tick)
        self.last_tick = tick
        alarms = {a['system'] for a in v.get('alarms', ())}
        for system in sorted(alarms - self.active_alarms):
            self.last_alarm = {3: 'reactor', 21: 'seismic', 7: 'electrical', 8: 'lifesupp', 14: 'comms', 57: 'mushroom mixup', 58: 'avert crash'}.get(system, '')
            self.alarm_count += 1
        self.active_alarms = alarms
        if self.field is None and v.get('field'):
            self.field = v['field']
            self.places, self.pattern, self.specific = map_vocabulary(self.field)
        room = maps.current_room(v) or room_name(v['area'])
        if v['area'] == 'Hallway' and not maps.dynamic(v):
            room = nearby_passage(v.get('x'), v.get('y'))
        self.memory.observe(v, room, color, sighting_room)
        # A visit is independent of accepting an invitation. Keep at most
        # one, only after entering that room. Remember a visible suit,
        # never an identity inferred from the meeting roster.
        if self.invitation and self.invitation[1] == room and not v.get('in_vent'):
            shade = self.invitation[0]
            seen = any(c.shade == shade and c.seen == tick and c.room == room
                       for c in self.memory.visible.values())
            if not self.visit or self.visit[0] != self.memory.meeting or seen or not self.visit[-1]:
                self.visit = self.memory.meeting, shade, room, tick, seen
        self.room = room
        if not self.rooms or self.rooms[-1][1] != self.room:
            self.rooms.append((tick, self.room))
        for other in v['nearby']:
            actor = other['id']
            if actor < 0 or not color(other['color']) or not other.get('visible', True):
                continue
            if actor in self.proximity and color(other['color']) != self.proximity[actor][0]:
                self._forget_proximity(actor)
            self.seen[actor] = Seen(actor, other['color'], sighting_room(v, other, room), tick,
                                    other['distance'], other['x'], other['y'])
        for body in v['bodies']:
            pos = body['color'], round(body['x'], 1), round(body['y'], 1)
            if pos in self.bodies:
                continue
            scene = sighting_room(v, body, room)
            self.bodies[pos] = (tick, scene)
            self.report = (tick, scene, color(body['color']))
            shade = color(body['color']) or 'unidentified'
            self.last_pair = self.pair_before(prior_frame, body, v['nearby'])
            self.memory.events.append((tick, f'{shade} body by {scene}'))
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
                # A recent sighting by the same spot is weaker than seeing
                # a suit and the body together. Keep the observer's clock,
                # never assume when someone died or where they went next.
                elapsed = tick - obs.tick
                if elapsed:
                    score *= max(.18, 1. - elapsed / 6000.)
                    self.earlier_at_scene[obs.player] = obs.room, elapsed
                else:
                    self.earlier_at_scene.pop(obs.player, None)
                self.guesses[obs.player] += score
                self.associations[obs.player] = scene
                prior = self.proximity.get(obs.player, ('', 0.))[1]
                self.proximity[obs.player] = color(obs.color), prior + score

    @staticmethod
    def pair_before(prior, body, now):
        # Describe the order of two visible events, never a killer ID.
        # Require the two suits to have shared one view, avoid identifying
        # a companion out of a crowd or through a conflicting disguise.
        if len(prior) < 2 or not (shade := color(body['color'])):
            return None
        fallen = [s for s in prior if s.color == body['color']]
        if len(fallen) != 1 or any(p.get('visible', True) and
                (p['color'] == body['color'] or p['id'] == fallen[0].player) for p in now):
            return None
        person = fallen[0]
        if not hypot(person.x - body['x'], person.y - body['y']) <= 1.25:
            return None
        close = [s for s in prior if s.player != person.player and
                 hypot(s.x - person.x, s.y - person.y) <= 1.7]
        if len(close) != 1:
            return None
        peer = close[0]
        if (sum(s.color == peer.color for s in prior) != 1 or
                not hypot(peer.x - body['x'], peer.y - body['y']) <= 2.25 or
                any(p.get('visible', True) and ((p['id'] == peer.player) !=
                    (p['color'] == peer.color)) for p in now)):
            return None
        return person.player, peer.player, shade, color(peer.color)

    def recent(self, tick, *, alive=None):
        return sorted((s for s in self.seen.values() if tick - s.tick < 27500 and
                       (alive is None or s.player in alive)), key=lambda x: (-x.tick, x.distance))

    def hear(self, line, v, *, my_name=''):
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
        # In my notes I know my own name means my current visible color.
        # Do not guess anyone else's name from a seat number, or change
        # the public line itself. An ambiguous color stays unresolved.
        if (my_name and re.fullmatch(HANDLE, my_name) and my_name.casefold() in content.casefold()):
            active = [p for p in players if not p['disconnected']]
            me = next((p for p in active if p['id'] == v['player'] and not p['dead']), None)
            if me and sum(p['color'] == me['color'] for p in active) == 1:
                if shade := color(me['color']):
                    content = re.sub(r'\b' + my_name + r'\b', shade, content, flags=re.I)
        self.memory.public(color(source['color']), content)
        words = tokens(content)
        names = tuple(p['id'] for p in players if not p['disconnected'] and color(p['color']).lower() in words)
        located, account = location(content, self.places, self.pattern)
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
            asserted, account = location(' '.join(statements), self.places, self.pattern)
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
        # Retain the label actually heard. Do not reinterpret a prior
        # post using a changed appearance or a duplicated name.
        shade = color(source['color'])
        distinct = sum(color(p['color']) == shade for p in players if not p['disconnected']) == 1
        claim = Claim(speaker, v['tick'], located, names, accuses, question, content, account,
                      shade if distinct else '')
        seen = self.seen.get(speaker)
        if (claim.account and seen and color(seen.color) == color(source['color']) and
                seen.room in self.specific and located in self.specific and 0 <= self.last_tick - seen.tick < 2200
                and not words.intersection(ROUTE_WORDS) and speaker not in self.compared):
            # One sighting cannot turn repeated chat into independent evidence.
            # A weak social signal must never erase a stronger personal clue.
            self.compared.add(speaker)
            if located == seen.room:
                if self.trust[speaker] < 1.5:
                    self.trust[speaker] = min(1.5, self.trust[speaker] + .55)
            elif self.suspicions[speaker] < 1.8:
                self.suspicions[speaker] = min(1.8, self.suspicions[speaker] + .8)
        # An invitation is a public suggestion, never a command, a
        # sighting or proof that anyone will be there. Remember only the
        # apparent speaker and a single map room, never executable text.
        if self.invitation and self.invitation[0] == shade and (
                not distinct or RETRACT.search(low) or NEGATIVE.search(low) and MEET_UP.search(low)):
            self.invitation = None
        if (distinct and shade in COLORS and located in self.specific and MEET_UP.search(low)
                and not NEGATIVE.search(low) and not RETRACT.search(low)
                and not re.search(r"\b(?:did|was|were|didnt|earlier|before|why|yesterday|said|told)\b", low)
                and len(self.mentioned_rooms(low)) == 1):
            self.invitation = shade, located
        self.claims.append(claim)
        return claim

    def mentioned_rooms(self, text):
        return {self.places[r.lower()] for r in self.pattern.findall(room_text(text))}

    def walk_remarks(self):
        """Recall my own confirmed posts together, including a short follow-up.

        They can both be lies. Neither is a command or an observation.
        A retraction supersedes prior talk, even after a change of subject.
        """
        current = self.memory.meeting
        lines = [s for meeting, s in self.stories if meeting == current and s][-2:]
        if not current or not lines:
            return ''
        if len(lines) == 1 or RETRACT.search(lines[-1].lower()):
            return lines[-1]
        return tuple(lines)

    def meetup_recall(self, prompts):
        """Only answer from a personal visit since the last discussion."""
        if not self.visit or not prompts:
            return ''
        number, shade, place, when, seen = self.visit
        if number + 1 != self.memory.meeting or not 0 <= self.last_tick - when <= 120000:
            return ''
        if not any(q.room == place or shade.lower() in tokens(q.text)
                   or re.search(r'\b(?:meet|meetup|met|invite|show up)\b', q.text, re.I)
                   for q in prompts):
            return ''
        what = f'I saw a {shade} suit there' if seen else f'No confirmed sighting of {shade} there'
        return f'{shade} suggested {place} last meeting. I went by. {what}.'

    def meetup_note(self):
        if not self.invitation:
            return ''
        speaker, room = self.invitation
        return f'{speaker} mentioned meeting up in {room} (unverified chat)'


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

    def location_pair(self, players, interested=None):
        """Two short first-person accounts heard this meeting. No finding of guilt."""
        visible = {p['id']: color(p['color']) for p in players if not p['disconnected']}
        alive = {p['id'] for p in players if not p['dead'] and not p['disconnected']}
        latest = {}
        for claim in reversed(self.current_claims):
            who, name = claim.speaker, claim.spoken_as
            if (not name or not claim.account or claim.question or who not in alive or
                    visible.get(who) != name or self.names.get(who) != name or
                    interested is not None and name not in interested or
                    list(visible.values()).count(name) != 1 or claim.room not in self.book.specific):
                continue
            # Don't compare sightings, quotations, timed accounts or travel
            # stories. Even a bare change could reflect two parts of a trip.
            match = re.fullmatch(r"(?:i was|i am|i'm|im)\s+(?:in|at|near)\s+(?:the )?"
                                 r"([a-z0-9 ]+?)[.!]?", claim.text.strip(), re.I)
            if not match or self.book.places.get(match[1].lower()) != claim.room:
                continue
            last = latest.setdefault(who, claim.room)
            if last != claim.room:
                return f'Chat only: {name} said {claim.room}, later said {last}. Timing unknown.'

    def _disputes(self, v):
        """Only compare claims in the public conversation this player received."""
        accounts = {}
        seen = set()
        reported = {}
        for c in self.current_claims:
            if c.account and c.room in self.book.specific and not tokens(c.text).intersection(ROUTE_WORDS):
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
                    place = self.book.places.get(match[3].lower().strip())
                    if (len(target) == 1 and place in self.book.specific and dead and (not match[2] or match[2].lower() in dead)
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
            old, new = (self.book.places.get(match[n].lower()) for n in (2, 3))
            if (old not in self.book.specific or new not in self.book.specific or
                    new == old or accounts.get(subject) != new):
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
                heard = 0. if self.speaking_since is None else max(0., now - self.speaking_since)
                duration = self.rng.uniform(*self.language.decisions.vote_window(m['seconds_left'], size, heard))
            else:
                duration = self.rng.uniform(12, 22)
            self.vote_time = now + max(.05, min(duration, m['seconds_left'] - 2.8))
        for line in frame['speech']:
            claim = self.book.hear(line, v, my_name=frame.get('label', ''))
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
