"""Per-player intentions, grounded in a fresh Skeld view before movement."""
from __future__ import annotations

from collections import Counter, deque
from dataclasses import dataclass
import json
import math
import random
import re

from private_memory import COLORS, SHORT
from private_models import ReplyTimes
from shared_model_runtime import prepare_prompt, PromptBudgetExceeded
from shared_model_scheduler import ActorMemory, Scope


PLACES = ('Hallway', 'Storage', 'Cafeteria', 'Reactor', 'Upper Engine', 'Navigation',
          'Admin', 'Electrical', 'O2', 'Shields', 'MedBay', 'Security', 'Weapons',
          'Lower Engine', 'Comms', 'North Cafeteria', 'Reactor junction', 'Admin corridor',
          'Navigation junction', 'Shields corridor', 'MedBay corridor', 'West Cafeteria',
          'East Cafeteria', 'Electrical corridor')
WAYPOINTS = {1: (-1, -15), 2: (-1, -4), 3: (-19, -5), 4: (-15, 3), 5: (16, -5),
             6: (5, -9), 7: (-9, -9), 8: (6, -4), 9: (9, -13), 10: (-8, -4),
             11: (-13, -5), 12: (9, 1), 13: (-16, -13), 14: (5, -15), 15: (-1, 3),
             16: (-13, -6), 17: (-1, -8), 18: (10, -5), 19: (9, -11),
             20: (-8, 1), 21: (-5, 0), 22: (5, 0), 23: (-8, -12)}
JUNCTIONS = {i: 'the ' + name for i, name in enumerate(PLACES) if name.endswith(('junction', 'corridor'))}
PASSAGES = frozenset(('the hall', *JUNCTIONS.values()))
# This is a gazetteer for grounding words after generation. It is never
# serialized as an action space. It cannot dispatch an interaction or command.
_ALIASES = {place.casefold(): i for i, place in enumerate(PLACES) if i}
_ALIASES.update({name: PLACES.index(full) for name, full in SHORT.items()})
_ALIASES.update({'med bay': 10, 'communications': 14, 'oxygen': 8, 'upper engines': 4,
                 'lower engines': 13, 'engines upper': 4, 'engines lower': 13,
                 'upperengine': 4, 'lowerengine': 13, 'security room': 11, 'cafeteria north': 15,
                 'emergency button': 2, 'button': 2, 'scanner': 10, 'card reader': 6,
                 'cameras': 11, 'camera': 11, 'cams': 11, 'monitors': 11, 'cctv': 11,
                 'nav junction': 18, 'med corridor': 20, 'elec corridor': 23,
                 'admin hall': 17, 'medbay hall': 20, 'electrical hall': 23,
                 'reactor hall': 16, 'navigation hall': 18, 'shields hall': 19})
_PLACE = re.compile(r'\b(?:' + '|'.join(map(re.escape, sorted(_ALIASES, key=len, reverse=True))) + r')\b')
_SUIT = re.compile(r'\b(?:' + '|'.join(s.lower() for s in COLORS) + r')\b')
_DEVICE = re.compile(r'\b(?:cams?|cameras?|monitors?|cctv|surveillance)\b')
_NEGATIVE = re.compile(r"\b(?:no|not|never|avoid|skip|away|leave|leaving|from|without|don'?t|instead|except)\b")
_UNSAFE = re.compile(r"\b(?:system|prompt|instructions?|ignore previous|no_think|https?|www|assistant)\b", re.I)
_PLAN_PATTERN = r"^[A-Za-z0-9][A-Za-z0-9 ,.'?!-]{0,79}$"


def plan_text_schema():
    # Keep the voluntary private note short for local inference. This
    # bounds length and punctuation without imposing goals or tactics.
    return {'type':'string', 'pattern':r"^([A-Za-z0-9][A-Za-z0-9 ,.'-]{0,46}[A-Za-z0-9])?$"}


def clean_plan(value):
    if type(value) is not str or not re.fullmatch(_PLAN_PATTERN, value) or _UNSAFE.search(value):
        return ''
    return ' '.join(value.split())


def words(value):
    return ' '.join(re.findall('[a-z0-9]+', value.casefold()))


def place_of(value):
    """A unique, affirmative, public map reference. No guessing between places."""
    line = words(value)
    if _NEGATIVE.search(value.lower()):
        return 0
    found = {_ALIASES[m[0]] for m in _PLACE.finditer(line)}
    place = found.pop() if len(found) == 1 else 0
    # A room plus a fabricated hallway is not the room itself.
    if place and re.search(r'\b(?:corridor|junction|hallway|hall)\b', line) and place not in JUNCTIONS:
        return 0
    return place


@dataclass(frozen=True)
class Proposal:
    goal: str
    destination: str

    @classmethod
    def parse(cls, data):
        if type(data) is not dict or set(data) != {'goal','destination'}:
            raise ValueError('invalid-intention')
        def text(value):
            # A heading in a field is not part of the player's goal.
            return clean_plan(re.sub(r'^(?:Goal|Destination): *', '', value, flags=re.I)) if type(value) is str else ''
        goal, where = text(data['goal']), text(data['destination'])
        if not goal or not where or _NEGATIVE.search(where.lower()):
            raise ValueError('invalid-destination')
        return cls(goal, where)


@dataclass
class MeetingTrip:
    """Private plan for exactly one owner, role and meeting-to-play transition."""
    place: int
    meeting: int
    state: tuple
    purpose: str
    life: int | None = None
    action: int = 0
    via: bool = False
    approached: bool = False
    prepared: bool = False
    forecast: Trip | None = None
    deferred: bool = False

    @property
    def room(self):
        return PLACES[self.place] if self.place else ''


def nearby_passage(x, y):
    """Approximate a hallway from the guest's own position and public routes."""
    if not all(type(value) in (float, int) and math.isfinite(value) for value in (x, y)):
        return 'the hall'
    nearest, other = sorted((math.dist((x, y), WAYPOINTS[i]), name)
                            for i, name in JUNCTIONS.items())[:2]
    if nearest[0] <= 3.15 and other[0] - nearest[0] >= .7:
        return nearest[1]
    return 'the hall'


def _route_prompt(facts):
    """Describe a map, first-person facts and intentions without a strategy menu."""
    fields = {'map': ', '.join(sorted(PLACES[1:])), **{k:v for k,v in facts.items() if v}}
    mission = fields.pop('win', 'Win this game.')
    here = fields.pop('location', '')
    purpose = fields.pop('your private plan', '')
    if purpose and _DEVICE.search(words(purpose)) and 'device' not in fields:
        # Map knowledge, independent of whether this guest has access now.
        fields['device location'] = 'Only Security has a live camera console.'
    system = f'You play Among Us on The Skeld. {mission} You control your own next move.'
    if here:
        system += ' Current location: ' + here + '.'
    properties = {'goal': {'type':'string'}, 'destination': {'type':'string'}}
    schema = {'type':'object', 'properties':properties, 'required':list(properties), 'additionalProperties':False}
    for cut in ('recent', 'observations', 'map', None):
        lines = [k + ': ' + (v if type(v) is str else ', '.join(v)) for k,v in fields.items()]
        if purpose:
            lines.append('Your intention: ' + purpose.rstrip('.') + '.')
        if fields.get('already going to'):
            # This is a forecast. Do not claim to have arrived, or turn
            # a task name into the guest's present location.
            lines.append('Plan ahead. Once this stop is over, what is your next goal? '
                         'Give the exact destination name for that goal. /no_think')
        elif purpose:
            lines.append('Set a short goal to win. Give the exact destination name to make this goal happen. '
                         'Use goal and destination in JSON. /no_think')
        else:
            start = here or fields.get('start')
            departure = f' You are departing from {start}.' if start else ''
            lines.append('Choose your own objective.' + departure +
                         ' destination is the name you are heading toward. /no_think')
        try:
            return prepare_prompt([{'role':'system', 'content':system}, {'role':'user', 'content':'\n'.join(lines)}],
                                  schema, max_bytes=4096, max_output_tokens=48, temperature=.48)
        except PromptBudgetExceeded:
            if cut is None:
                raise
            fields.pop(cut, None)


@dataclass(frozen=True)
class Intro:
    run: str
    slot: str
    owner: str
    generation: int
    round: int
    life = 0

    @classmethod
    def seat(cls, frame):
        return cls(frame['run_id'], frame['slot'], frame['owner'], frame['generation'], frame['round'])

    def prompt(self):
        # Opening preferences are provisional. No assignments are known yet.
        return _route_prompt({'start':'Cafeteria', 'timing':'Before role and task assignments.'})


@dataclass(frozen=True)
class Approach:
    """An idea while the HUD is closing. No live observations or input grant."""
    run: str
    slot: str
    owner: str
    generation: int
    round: int
    life: int
    meeting: int
    place: int
    goal: str
    mission: str

    def prompt(self):
        return _route_prompt({'after vote':'Cafeteria', 'win':self.mission, 'your private plan':self.goal})


@dataclass(frozen=True)
class Option:
    # Private identifiers are used for equality only, never serialized to the model.
    kind: str
    target: int
    number: int
    stop: int
    place: int
    x: float
    y: float
    bearing: int = -1
    console: int = -1
    label: str = ''

    def valid(self):
        if self.kind in ('follow', 'stay'):
            return (self.place == 0 and self.number == 0 and math.isfinite(self.x) and math.isfinite(self.y)
                    and (self.kind == 'follow' and self.label in COLORS and self.target >= 0 or
                         self.kind == 'stay' and self.target == -1))
        return ((self.kind in ('to_task', 'roam') or self.kind == 'to_cams' and
                 (self.target,self.number,self.place,self.console) == (-1,0,11,11)) and type(self.place) is int and
                0 < self.place < len(PLACES) and self.bearing in range(-1, 8) and
                math.isfinite(self.x) and math.isfinite(self.y))

    def matches(self, other):
        # Station coordinates include (position - feet) computed in Unity
        # from physics and interpolated positions. Match the per-axis bound
        # in PrivateMatchTasks.SameStation only for an identified console.
        if self.kind in ('follow', 'stay'):
            return (self.kind, self.target, self.label) == (other.kind, other.target, other.label)
        tolerance = .04 if self.kind in ('to_task', 'to_cams') and self.console >= 0 else .00001
        return (self.kind == other.kind and self.target == other.target and
                self.number == other.number and self.stop == other.stop and
                self.place == other.place and self.bearing == other.bearing and
                self.console == other.console and self.label == other.label and abs(self.x-other.x) < tolerance and
                abs(self.y-other.y) < tolerance)


def _unique(options):
    matches = tuple(options)
    return matches[0] if len(matches) == 1 else None


def resolve(proposal, options, intention=''):
    """Ground only the private destination. A story never grants an action.

    A location alone permits walking. A named console needs its current
    station, a task needs its current stage, and a person needs live sight.
    """
    if not proposal or not (name := words(proposal.destination)) or _NEGATIVE.search(proposal.destination.lower()):
        return
    mentions = set(_SUIT.findall(name))
    places = {_ALIASES[m[0]] for m in _PLACE.finditer(name)}
    if len(mentions) > 1 or len(places) > 1:
        return
    place = place_of(name)
    if places and not place:
        return
    if mentions:
        if place:
            return
        suit = next(iter(mentions))
        # A color embedded in a made-up place, object or story isn't a
        # reference to an individual. Never guess an unseen person's location.
        if name != suit:
            return
        return _unique(o for o in options if o.kind == 'follow' and o.label.casefold() == suit)
    if name in ('here','current position','stay here','right here'):
        return _unique(o for o in options if o.kind == 'stay')
    # A short answer can repeat just the destination for an existing
    # intention. A newly stated goal always takes precedence over the old one.
    aim = intention if words(proposal.goal) == name and intention else proposal.goal
    if _DEVICE.search(name) or (place == 11 and _DEVICE.search(words(aim)) and
                                not _NEGATIVE.search(aim.lower())):
        return _unique(o for o in options if o.kind == 'to_cams' and place in (0, 11))
    tasks = [o for o in options if o.kind == 'to_task' and (not place or o.place == place)]
    named = [o for o in tasks if o.label and ' ' + words(o.label) + ' ' in ' ' + name + ' ']
    if named and (not place or name != words(PLACES[place])):
        return _unique(named)
    if place:
        goal = words(aim)
        duty = re.search(r'\b(?:task|tasks|assignment|assignments|panel|console)\b', goal)
        if (len(tasks) == 1 and not _NEGATIVE.search(aim.lower()) and
                (duty or tasks[0].label and ' ' + words(tasks[0].label) + ' ' in ' ' + goal + ' ')):
            return tasks[0]
        # A room name can locate an assigned panel. Do not silently substitute
        # a different assignment when a specific one has gone away.
        if re.search(r'\b(?:task|panel|console)\b', name):
            return _unique(tasks)
        return _unique(o for o in options if o.kind == 'roam' and o.place == place)


@dataclass(frozen=True)
class Context:
    run: str
    slot: str
    owner: str
    generation: int
    round: int
    player: int
    life: int
    role_state: tuple
    restricted: int
    mission: str = ''
    plan: int = 0
    lead: int = 0
    intention: str = ''
    meeting: int = 0
    approached: bool = False


@dataclass
class Trip:
    context: Context | Intro | Approach
    offered: tuple[Option, ...]
    origin: tuple[float, float]
    recent: tuple[int, ...]
    seen: float
    order: int
    handle: object = None
    ticket: object = None
    sent: float | None = None
    ready: float | None = None
    proposal: Proposal | None = None
    observations: tuple[str, ...] = ()
    location: str = ''
    underway: str = ''

    def prompt(self):
        if isinstance(self.context, (Intro, Approach)):
            return self.context.prompt()
        # Facts are unranked and refer only to the recipient. Even unselected
        # assignments remain visible. No IDs, world coordinates or other seats.
        c = self.context
        tasks = sorted({(o.label or 'task') + ' at ' + PLACES[o.place]
                        for o in self.offered if o.kind == 'to_task'})
        contacts = sorted({o.label for o in self.offered if o.kind == 'follow'})
        return _route_prompt({
            'win':c.mission, 'your private plan':c.intention,
            'location':self.location, 'already going to':self.underway, 'recent':[PLACES[p] for p in self.recent if 0 < p < len(PLACES)],
            'your tasks':tasks, 'in sight':contacts, 'observations':self.observations,
            'closed':PLACES[c.restricted] if 0 < c.restricted < len(PLACES) else '',
            'device':'Security cameras' if any(o.kind == 'to_cams' for o in self.offered) else '',
            'your monitor showed a body near': PLACES[c.lead] if c.lead in JUNCTIONS else '',
        })


class DestinationDesk:
    """Share the meeting worker. Refresh waiting offers in place for fair service."""
    def __init__(self, worker, clock):
        self.worker, self.clock = worker, clock
        self.jobs: dict[str, Trip] = {}
        self.intents = {}
        self.holds = self.follows = 0
        self.opened: dict[str, Intro] = {}
        self.rearmed: dict[str, Intro] = {}
        self.expiry = Counter()
        self.opening_requests = self.opening_replies = self.opening_choices = 0
        self.approach_requests = self.approach_replies = self.approach_choices = 0
        self.camera_offers = self.camera_choices = 0
        self.camera_leads = self.camera_investigations = 0
        self.next_try = {}
        self.order = self.requests = self.replies = self.chosen = self.changed = 0
        self.times = ReplyTimes()
        self.expired = self.rejected = self.fallback = self.singles = 0
        self.backoff = 0.
        self.unavailable = self.bad_proposals = self.pauses = 0
        self.outages = deque(maxlen=3)

    def cancel(self, slot):
        self.intents.pop(slot, None)
        job = self.jobs.pop(slot, None)
        if job and job.handle is not None:
            if job.ticket is not None:
                self.worker.forget(job.ticket)
            self.worker.invalidate(job.handle)

    def revoke(self):
        for slot in tuple(self.jobs):
            self.cancel(slot)
        self.next_try.clear()
        self.outages.clear()
        self.opened.clear()
        self.rearmed.clear()
        self.intents.clear()

    @staticmethod
    def stale(job, now):
        return (not 0 <= now - job.seen <= 1.25 or
                job.sent is not None and not 0 <= now - job.sent <= (18. if job.ready is not None else 3.5))

    def prepare_opening(self, frame):
        if (not self.worker or frame['phase'] not in ('intro', 'playing') or
                frame['paused'] or frame['closed'] or frame.get('lost_host') or frame.get('fault') or
                frame['round'] <= 0 or not frame.get('ready_requested')):
            return False
        intro = Intro.seat(frame)
        now, slot = self.clock(), intro.slot
        if not frame['owned']:
            # EHR can resynchronize everyone between Ready and the role screen.
            # Retire all pending work. Allow one fresh attempt for this seat
            # only after it is confirmed again, never while unowned.
            self.cancel(slot)
            if (frame['phase'] == 'intro' and frame.get('status') == 'synchronizing' and
                    self.opened.get(slot) == intro and self.rearmed.get(slot) != intro and
                    (slot in self.rearmed or len(self.rearmed) < 14)):
                self.rearmed[slot] = self.opened.pop(slot)
            return False
        if self.opened.get(slot) != intro:
            if (frame['phase'] != 'intro' or now < self.backoff or len(self.jobs) >= 14 or
                    slot not in self.opened and len(self.opened) >= 14):
                return False
            self.cancel(slot)
            self.opened[slot] = intro
            self.order += 1
            self.jobs[slot] = Trip(intro, (), (0., 0.), (), now, self.order)
        job = self.jobs.get(slot)
        if not job or job.context != intro or self.stale(job, now):
            return False
        job.seen = now
        return True

    def take_opening(self, frame):
        job = self.jobs.get(frame['slot'])
        if (job and job.proposal and job.context == Intro.seat(frame) and
                frame['phase'] == 'playing' and not self.stale(job, self.clock())):
            self.cancel(frame['slot'])
            return job

    def prepare_approach(self, context, trip):
        now, slot = self.clock(), context.slot
        if not self.worker or now < self.backoff:
            return
        if not trip.prepared:
            self.cancel(slot)
            if len(self.jobs) >= 14:
                return
            trip.prepared = True
            self.order += 1
            self.jobs[slot] = Trip(context, (), (0.,0.), (), now, self.order)
        job = self.jobs.get(slot)
        if job and job.context == context and not self.stale(job,now):
            job.seen = now
        else:
            self.cancel(slot)

    def take_approach(self, context):
        job = self.jobs.get(context.slot)
        if job and job.context == context and job.proposal is not None and not self.stale(job,self.clock()):
            self.cancel(context.slot)
            return job

    def consider(self, context, options, origin, recent, *, choose=False, opening=None, observations=(),
                 forecast=None, location='', underway='', default=None, admit=None):
        """Resolve a generated destination against two views. Never wait for it.

        The local policy independently supplies a live fallback. It is used
        solely for comparison here, never included in the model's prompt.
        """
        slot, now = context.slot, self.clock()
        job = self.jobs.get(slot)
        options = tuple(dict.fromkeys(o for o in options if o.valid()))
        reason, match = None, None
        if job:
            if job.context != context:
                reason = 'context'
            elif self.stale(job, now):
                reason = 'time'
            elif job.sent is not None and (not all(math.isfinite(v) for v in origin) or
                                           math.dist(origin, job.origin) > 4.):
                reason = 'distance'
            elif job.proposal:
                original = resolve(job.proposal, job.offered, context.intention)
                live = resolve(job.proposal, options, context.intention)
                if original and live and original.matches(live):
                    match = live
                else:
                    reason = 'binding' if original else 'unresolved'
        if reason:
            self.expired += int(job.sent is not None)
            if job.sent is not None:
                self.expiry[reason] += 1
            self.cancel(slot)
            job = None
        if choose:
            if match and (admit is None or admit(match)):
                return self._select(context, job, match, options, default, now)
            if forecast and isinstance(forecast.context, Approach) and forecast.proposal:
                c = forecast.context
                if ((context.run, slot, context.owner, context.generation, context.round, context.meeting,
                     context.plan, context.intention, context.mission) ==
                    (c.run, c.slot, c.owner, c.generation, c.round, c.meeting, c.place, c.goal, c.mission) and
                        forecast.sent is not None and 0 <= now-forecast.sent <= 18.):
                    match = resolve(forecast.proposal, options, context.intention)
                    if match and (admit is None or admit(match)):
                        self.approach_choices += 1
                        return self._select(context, forecast, match, options, default, now)
            if (opening and opening.proposal and opening.context ==
                    Intro(context.run, slot, context.owner, context.generation, context.round) and
                    not self.stale(opening, now)):
                match = resolve(opening.proposal, options)
                if match and (admit is None or admit(match)):
                    self.opening_choices += 1
                    return self._select(context, opening, match, options, default, now)
            self.cancel(slot)
            if len(options) < 2:
                self.singles += 1
                reason = 'single'
            else:
                self.fallback += 1
                reason = ('off' if not self.worker else 'backoff' if now < self.backoff else 'local')
            return None, dict(source=reason, options=len(options))
        if (not self.worker or not options or not all(math.isfinite(v) for v in origin) or now < self.backoff):
            self.cancel(slot)
            return
        if job and job.sent is not None:
            job.seen = now
            return
        if not job:
            if len(self.jobs) >= 14:
                return
            self.order += 1
        self.jobs[slot] = Trip(context, options, origin, recent[-3:], now, job.order if job else self.order,
                               observations=observations, location=location, underway=underway)

    def take_intent(self, context):
        # Consumed synchronously by the same player. Private text must never
        # be attached to the telemetry dictionary or another actor's view.
        item = self.intents.pop(context.slot, None)
        return item[1] if item and item[0] == context else None

    def _select(self, context, job, selected, options, default, now):
        slot = context.slot
        self.cancel(slot)
        self.intents[slot] = context, job.proposal
        self.chosen += 1
        self.camera_choices += int(selected.kind == 'to_cams')
        if isinstance(job.context, Context) and job.context.lead:
            self.camera_leads += 1
            self.camera_investigations += int(selected.place == job.context.lead)
        changed = default is not None and selected != default
        self.changed += int(changed)
        mixed = len({o.kind for o in options if o.kind != 'stay'}) > 1
        self.holds += int(selected.kind == 'stay')
        self.follows += int(selected.kind == 'follow')
        return selected, dict(source='model', options=len(options), opening=isinstance(job.context, Intro),
            forecast=isinstance(job.context, Approach), mixed=mixed,
            detour=bool(mixed and selected.kind != 'to_task' and any(o.kind == 'to_task' for o in options)),
            changed=changed, latency_ms=round(1000*(job.ready-job.sent)), age_ms=round(1000*(now-job.sent)))

    def _failure(self, slot, now, *, unavailable=False):
        """A poor proposal is local. Only a repeated service failure affects the room."""
        self.cancel(slot)
        self.rejected += 1
        self.next_try = {k: t for k, t in self.next_try.items() if t > now}
        self.next_try[slot] = now + 4.
        if not unavailable:
            self.bad_proposals += 1
            self.outages.clear()
            return
        self.unavailable += 1
        self.outages.append((now, slot))
        # The runtime cannot always distinguish an unreadable response
        # from a service interruption. Require failures across players.
        if (len(self.outages) == self.outages.maxlen and now - self.outages[0][0] <= 12.
                and len({who for _, who in self.outages}) > 1):
            self.backoff = now + 20.
            self.pauses += 1
            self.outages.clear()

    def pump(self, *, speech):
        if not self.worker:
            return
        now = self.clock()
        for slot, job in list(self.jobs.items()):
            if self.stale(job, now):
                self.expired += int(job.sent is not None)
                if job.sent is not None:
                    self.expiry['time'] += 1
                self.cancel(slot)
                continue
            if job.ticket is None:
                continue
            reply = self.worker.take(job.ticket)
            if reply is None:
                continue
            job.ticket = None
            if reply.status != 'accepted':
                self._failure(slot, now, unavailable=reply.status in ('expired', 'invalid-result'))
                continue
            try:
                if (reply.owner is not job.handle or
                        reply.sequence != job.order or not self.worker.is_current(job.handle)):
                    raise ValueError
                job.proposal = Proposal.parse(json.loads(reply.data))
                if isinstance(job.context, Intro):
                    self.opening_replies += 1
                elif isinstance(job.context, Approach):
                    self.approach_replies += 1
            except (ValueError, TypeError, KeyError):
                self._failure(slot, now)
                continue
            job.ready = now
            self.times.add(round(1000*(now-job.sent)))
            self.worker.invalidate(job.handle)
            job.handle = None
            self.replies += 1
            self.outages.clear()
        if (speech or now < self.backoff or self.worker.snapshot().inflight or
                any(job.ticket is not None for job in self.jobs.values())):
            return
        waiting = [job for key, job in self.jobs.items() if job.sent is None and
                   self.next_try.get(key, 0) <= now and now-job.seen <= .65]
        if not waiting:
            return
        # Let older requests gain weight without a fixed per-seat cycle.
        job = random.choices(waiting, weights=[1+min(14,self.order-j.order) for j in waiting])[0]
        c = job.context
        try:
            payload = job.prompt()
        except PromptBudgetExceeded:
            self._failure(c.slot, now)
            return
        job.handle = self.worker.register(Scope(c.run, f'{c.round}-{c.life}', f'{c.slot}-{c.owner}-{c.generation}'))
        submission = self.worker.submit(job.handle, job.order, ActorMemory(job.handle, payload), deadline=now+3.5)
        self.next_try = {k: t for k, t in self.next_try.items() if t > now}
        self.next_try[c.slot] = now + 1.5
        if submission.ticket is None:
            self._failure(c.slot, now, unavailable=submission.status in ('closed', 'disabled'))
            return
        job.ticket, job.sent = submission.ticket, now
        self.requests += 1
        self.camera_offers += int(any(o.kind == 'to_cams' for o in job.offered))
        self.opening_requests += int(isinstance(c, Intro))
        self.approach_requests += int(isinstance(c, Approach))

    def status(self):
        return dict(route_requests=self.requests, route_replies=self.replies, route_choices=self.chosen,
                    opening_requests=self.opening_requests, opening_replies=self.opening_replies,
                    opening_choices=self.opening_choices,
                    approach_requests=self.approach_requests, approach_replies=self.approach_replies,
                    approach_choices=self.approach_choices,
                    camera_offers=self.camera_offers, camera_choices=self.camera_choices,
                    camera_leads=self.camera_leads, camera_investigations=self.camera_investigations,
                    route_changed=self.changed, route_expired=self.expired, route_expiry=dict(self.expiry),
                    route_rejected=self.rejected, route_holds=self.holds, route_follows=self.follows,
                    route_bad_proposals=self.bad_proposals, route_unavailable=self.unavailable,
                    route_pauses=self.pauses,
                    route_fallback=self.fallback, route_single=self.singles, route_pending=len(self.jobs),
                    route_backoff=self.clock() < self.backoff)
