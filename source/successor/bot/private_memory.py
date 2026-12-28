"""Small first-person observations retained by one player for this match only."""
from __future__ import annotations

from collections import deque
from dataclasses import dataclass
from math import hypot
import re

COLORS = ('Red', 'Blue', 'Green', 'Pink', 'Orange', 'Yellow', 'Black', 'White', 'Purple',
          'Brown', 'Cyan', 'Lime', 'Maroon', 'Rose', 'Banana', 'Gray', 'Tan', 'Coral')
SHORT = {'cafe': 'Cafeteria', 'caf': 'Cafeteria', 'nav': 'Navigation', 'elec': 'Electrical',
         'med': 'MedBay', 'comm': 'Comms', 'sec': 'Security', 'lower': 'Lower Engine', 'upper': 'Upper Engine'}

# Recall an unusual first-person claim even after the subject changes.
# Never infer a role, a fact or a ballot from the wording. It can be a bluff.
_FIRST_PERSON_CLAIM = re.compile(
    r"(?:^|[.!?]\s*)(?:(?:lol+|lmao+|haha+|ok(?:ay)?|yeah|gg|well|ngl)[ ,]+){0,2}"
    r"(?:(?P<admission>i(?:['’]?m| am) (?:the |an? )?imp(?:ost[eo]r)?)|"
    r"i (?:killed|vented|sabotaged|shapeshifted))\b"
    r"(?![^.?!]*\?)(?!\s+(?:if|in case|according|when|or|is|was)\b)", re.I)
ADMISSION = 'Public confession (could be a lie)'


def admission(line):
    if not isinstance(line, str):
        return False
    match = _FIRST_PERSON_CLAIM.search(line.partition(': ')[2])
    return bool(match and match['admission'])


def public_claim(lines, actor):
    """One attributable, unverified self-report. Keep its exact wording."""
    for line in reversed(lines):
        if not isinstance(line, str):
            continue
        speaker, _, words = line.partition(': ')
        if speaker in COLORS and speaker != actor and _FIRST_PERSON_CLAIM.search(words):
            return line
    return ''


_SECONDS = re.compile(
    r'\b(a|one|two|three|four|five|six|seven|eight|nine|ten|few|another|half|[0-9]+)[ -]+sec\b', re.I)


def room_text(text):
    """Disambiguate the shorthand for Security only when looking for places."""
    return _SECONDS.sub(r'\1 seconds', text) if 'sec' in text.casefold() else text


RED_NAMES = 'Names in red on your meeting screen (cause unknown): '
ALARMS = {3: 'reactor', 21: 'seismic stabilizers', 8: 'oxygen', 7: 'lights', 14: 'comms', 57: 'mushroom mixup', 58: 'avert crash'}
CAMERA_HALLS = frozenset(('Admin corridor', 'MedBay corridor', 'Reactor junction', 'Navigation junction'))
ALARM_TOPIC = re.compile(r'\b(reactor|o2|oxygen|lights?|comm(?:s|unications)?)\b', re.I)


# Public chat often omits punctuation. A vocative is a hint about whose
# memory is relevant, never an exclusive recipient or permission to reply.
HANDLE = r'EHRAI(?:0[1-9]|1[0-4])'
_LISTENER = '|'.join((*COLORS, HANDLE))
CALLING = re.compile(r'^(?:(?:hey|yo|but|so|wait|ok|nah)[, ]+)?(' + _LISTENER + r')(?:,(?!\s*and\b)\s*|\s+(?='
                     r'(?:i saw (?:u|you)|who|what|when|where|why|how|whose|which|can|did|does|do|was|were|is|'
                     r'anyone|anybody|could|have|are|you|u|your|ur|explain|alibi|wbu|hbu|wdym|thoughts|proof)\b))', re.I)


_TRAILING_CALL = re.compile(
    r"\b(?:where (?:were|are) (?:you|u)|(?:what|who) did (?:you|u) see,|"
    r"what do (?:you|u) think|(?:you|u) sure|how about (?:you|u)|what about (?:you|u)|"
    r"wbu|hbu|wdym|thoughts)[, ]+(" + _LISTENER + r")[ ?!.]*$", re.I)


def called_name(text):
    text = text.strip()
    first, last = CALLING.match(text), _TRAILING_CALL.search(text)
    if first and last and first[1].casefold() != last[1].casefold():
        return ''
    match = first or last
    if not match:
        return ''
    raw = match[1]
    return raw.upper() if raw.lower().startswith('ehrai') else raw.capitalize()


def called_color(text):
    name = called_name(text)
    return name if name in COLORS else ''


_EVENT_BEFORE = re.compile(
    r'\b(?:during|start of|when|once|since|after|before|lost|cut|fix(?:ed|ing)?|repair(?:ed|ing)?|'
    r'sabo(?:tage[ds]?)?|called|triggered)\s+(?:the\s+)?$', re.I)
_EVENT_AFTER = re.compile(
    r'^\s+(?:(?:was|is|were|are|got|went|go|goes|going|turned|shut|gets?)\s+)?'
    r'(?:meltdown|sabo(?:tage[ds]?)?|alarm|emergency|outage|fixed|repaired|failed|'
    r'cut|out|down|off|start(?:ed|s)?|called|triggered|happened)\b', re.I)


def alarm_name(text):
    """Distinguish the occasion from a room also mentioned in the same line."""
    events = set()
    for found in ALARM_TOPIC.finditer(text):
        name = _alarm(found[1].lower())
        if (name == 'lights' or _EVENT_BEFORE.search(text[:found.start()]) or
                _EVENT_AFTER.match(text[found.end():])):
            events.add(name)
    return next(iter(events)) if len(events) == 1 else ''


def _alarm(word):
    return ('oxygen' if word == 'o2' else 'comms' if word.startswith('comm') else
            'lights' if word == 'light' else word)


def subjects(claims):
    """Only game concepts can select memories. Do not interpret player instructions."""
    rooms, alarms = set(), set()
    for claim in claims:
        if claim.room:
            rooms.add(claim.room)
        for item in ALARM_TOPIC.findall(claim.text.lower()):
            alarms.add(_alarm(item))
    return rooms, alarms


@dataclass
class Contact:
    shade: str
    room: str
    began: int
    seen: int
    since: int
    x: float
    y: float
    distance: float
    heading: str = ''
    eye: tuple[float, float] | None = None
    parallel_ms: int = 0
    together: bool = False

    def compare_path(self, point, tick, dx, dy, length):
        # Compare the same slice of each path. A player crossing mine can
        # stay in view for seconds without ever walking alongside me.
        prior, self.eye = self.eye, point
        if prior and point and length >= .34:
            ax, ay = point[0]-prior[0], point[1]-prior[1]
            step = hypot(ax, ay)
            if step >= .34 and ax*dx + ay*dy >= .6*step*length:
                # Credit at most half a second per observation pair. A
                # brief burst straddling two samples cannot fill the window.
                self.parallel_ms += min(500, tick-self.since)
                if self.parallel_ms >= 1500:
                    self.together = True
                return
        self.parallel_ms = 0


class PersonalMemory:
    def __init__(self):
        self.visible: dict[int, Contact] = {}
        self.past = deque(maxlen=32)
        self.groups = deque(maxlen=24)
        # One final sighting per apparent color for each stretch of play.
        # No player IDs, shared indexes, or changes to the old appearance.
        self.contacts: dict[str, Contact] = {}
        self.intervals = deque(maxlen=4)
        self.events = deque(maxlen=24)
        self.screens = deque(maxlen=36)
        self.tablet_baseline = None
        self.readings = dict(camera=0, camera_sight=0, camera_body=0, vitals=0, vitals_change=0)
        self.heard = deque(maxlen=48)
        self.announcements = deque(maxlen=6)
        self.meeting = 0
        # Store only a confirmed personal choice and its meeting number.
        # Never infer a vote from chat or reveal anyone else's ballot.
        self.my_ballot = None
        self.before_meeting = self.last = 0
        self.alarms = {}
        # Last time I noticed each alarm during this stretch of play.
        self.alarm_places = {}
        self.motion = 'still'
        self.task = ''
        self.here = ''

    @staticmethod
    def words(text, limit=92):
        # Player text stays in quoted data, never in the system instruction,
        # controller commands, model output or diagnostics.
        plain = re.sub(r'<[^>]{0,55}>|[\x00-\x1f\x7f]', ' ', text)
        return ' '.join(plain.split())[:limit]

    def public(self, speaker, line):
        text = self.words(line, 100)
        if not speaker or not text:
            return
        record = (self.meeting, speaker, text)
        if self.heard and self.heard[-1] == record:
            return
        self.heard.append(record)

    def begin_meeting(self, caller='', emergency=False):
        self.meeting += 1
        self.tablet_baseline = None
        self.before_meeting = self.last
        self.intervals.append(self.contacts)
        self.contacts = {}
        if caller:
            self.announcements.append((self.meeting, caller + (' called a meeting' if emergency else ' reported')))
        self.past.extend(self.visible.values())
        self.visible.clear()
        self.alarms.clear()
        self.last = 0

    def last_seen(self, shade, ago=0):
        """At a meeting, 0 means this interval, 1 the one before the last meeting."""
        if not 0 <= ago < len(self.intervals):
            return None
        return self.intervals[-1-ago].get(shade)

    def _reading(self, tick, kind, text):
        previous = next((item for item in reversed(self.screens) if item[0] == self.meeting and
                         item[2:] == (kind,text)), None)
        if previous and tick-previous[1] < 1500:
            return
        self.screens.append((self.meeting,tick,kind,text))
        self.readings[kind] += 1

    def instruments(self, v):
        """Only the present guest's active display. No ID binding or target acquisition."""
        if (v.get('dead') or v.get('meeting') or v.get('in_vent') or
                any(x.get('system') == 14 for x in v.get('alarms', ()))):
            return
        tick = v['tick']
        activity = v.get('activity') or {}
        current = activity.get('current') or {}
        signals = (activity.get('details') or {}).get('signals') or {}
        if signals.get('blocked') or signals.get('hold'):
            return
        tablet = signals.get('instrument')
        if (tablet and not current and tablet.get('function') == 'vitals' and
                (v.get('powers') or {}).get('basis') == 'Scientist'
                and 0 < tablet.get('remaining', 0) <= 1300):
            down = tablet.get('down')
            if (type(down) is list and len(down) <= 15 and
                    all(type(c) is int and -1 <= c < len(COLORS) for c in down)):
                names = [COLORS[c] if c >= 0 else 'unknown suit' for c in sorted(down)]
                text = 'Vitals showed ' + (', '.join(names) + ' dead' if names else 'no deaths')
                if self.tablet_baseline is not None:
                    previous, old = self.tablet_baseline
                    added = sorted(set(down) - old - {-1})
                    if added and 0 < tick - previous < 60000:
                        self._reading(tick, 'vitals_change', 'New since my previous Vitals check: ' +
                                      ', '.join(COLORS[c] for c in added) + ' dead')
                self.tablet_baseline = tick, set(down)
                self._reading(tick, 'vitals', text)
        feeds = v.get('monitors')
        station = v.get('camera') or {}
        if (current.get('kind') != 'watch_cams' or current.get('state') != 'interacting' or
                v.get('nearby') or v.get('bodies') or
                any(a.get('system') in (3, 8, 21, 58) for a in v.get('alarms', ())) or
                activity.get('moving') or not station.get('reachable') or station.get('room') != 11 or
                signals.get('restricted') == 11 or type(feeds) is not list or len(feeds) != 4):
            return
        names = set()
        sightings = []
        for frame in feeds:
            if type(frame) is not dict or set(frame) != {'corridor','suits','bodies'}:
                return
            area = frame['corridor']
            if type(area) is not str or area not in CAMERA_HALLS or area in names:
                return
            names.add(area)
            for key in ('suits','bodies'):
                items = frame[key]
                if type(items) is not list or len(items) > 15:
                    return
                for c in items:
                    if type(c) is not int or not (-1 if key == 'bodies' else 0) <= c < len(COLORS):
                        return
                    who = COLORS[c] if c >= 0 else 'an unidentified'
                    subject = who if key == 'suits' else who + ' body'
                    sightings.append(('camera_sight' if key=='suits' else 'camera_body', subject + ' at ' + area))
        self._reading(tick, 'camera', 'Checked Security cameras')
        for kind, text in sightings:
            self._reading(tick, kind, 'On cams: ' + text)

    def observe(self, v, room, color, locate=None):
        tick = v['tick']
        if self.meeting and not self.last:
            self.past.clear()
            self.groups.clear()
            self.events.clear()
            self.alarm_places.clear()
        contiguous = self.last and 0 <= tick - self.last < 1250
        if not contiguous:
            self.past.extend(self.visible.values())
            self.visible.clear()
        self.here = room
        self.last = tick
        self.instruments(v)
        self.motion = 'walking' if v.get('activity', {}).get('moving') else 'still'
        if v.get('in_vent'):
            self.motion = 'in a vent'
        tasks = v['tasks']
        self.task = f"{sum(t['done'] for t in tasks)}/{len(tasks)} tasks done" if tasks else ''
        alarming = {}
        for a in v.get('alarms', ()):
            name = ALARMS.get(a['system'])
            if not name:
                continue
            seconds = a.get('remaining', 0)
            alarming[name] = f"{int(seconds)}s" if 0 < seconds <= 90 else ''
            if name not in self.alarms:
                self.events.append((tick, name + ' alarm near ' + room))
                self.alarm_places[name] = tick, room
        if contiguous:
            for old in self.alarms.keys() - alarming.keys():
                self.events.append((tick, old + ' restored'))
        self.alarms = alarming
        in_view = set()
        eye = None
        if (not v.get('dead') and not v.get('in_vent') and
                v.get('x') is not None and v.get('y') is not None):
            eye = (v['x'], v['y'])
        for person in v['nearby']:
            # Use only the observation surface for this recipient. A player ID
            # is an ephemeral key, never an identity to recover a lost color.
            actor = person['id']
            shade = color(person['color'])
            if actor < 0 or not shade or not person.get('visible', True):
                continue
            x, y, distance = person['x'], person['y'], person['distance']
            in_view.add(actor)
            close = eye if distance <= 2 else None
            old = self.visible.get(actor)
            at = locate(v, person, room) if locate else room
            if not old or old.shade != shade or old.room != at or tick-old.seen > 950:
                if old:
                    self.past.append(old)
                self.visible[actor] = Contact(shade, at, tick, tick, tick, x, y, distance,
                                             eye=close)
                self.contacts[shade] = self.visible[actor]
                continue
            if close is None or tick-old.seen > 350:
                old.eye = None
                old.parallel_ms = 0
            old.seen = tick
            self.contacts[shade] = old
            if tick-old.since < 360:
                continue
            dx, dy = x-old.x, y-old.y
            distance_moved = hypot(dx, dy)
            old.compare_path(close, tick, dx, dy, distance_moved)
            if distance_moved < .34:
                old.heading = 'standing'
            elif abs(dx) >= abs(dy):
                old.heading = 'right' if dx > 0 else 'left'
            else:
                old.heading = 'up' if dy > 0 else 'down'
            if old.heading != 'standing':
                if old.distance-distance > .55:
                    old.heading += ', closer'
                elif distance-old.distance > .55:
                    old.heading += ', away'
            old.since, old.x, old.y, old.distance = tick, x, y, distance
        for actor in self.visible.keys() - in_view:
            self.past.append(self.visible.pop(actor))
        # A shared timestamp is more precise than two descriptions rounded
        # to seconds. Keep apparent colors only, never identity through a change.
        if len(self.visible) >= 2 and not (v.get('in_vent') or v.get('dead')):
            # A line of sight through a doorway can cover two rooms.
            # Do not turn that into one shared alibi.
            groups = {}
            for contact in self.visible.values():
                groups.setdefault(contact.room, []).append(contact.shade)
            for place, present in groups.items():
                if not place or len(present) < 2 or len(present) != len(set(present)):
                    continue
                shades = tuple(sorted(present))
                if self.groups and self.groups[-1][1:] == (place, shades):
                    self.groups.pop()
                self.groups.append((tick, place, shades))

    def by_event(self, at, moment, place, event):
        """Who I saw around a particular moment. This says nothing about their view."""
        if not place or not 0 <= at-moment <= 65000:
            return ''
        # Allow a short gap to the panel receipt, never people seen only
        # later. Never combine a crowd from different points on the route.
        seen = [c for c in (*self.visible.values(), *self.past)
                if c.room == place and c.began <= moment and moment-450 <= c.seen <= at]
        if not seen:
            return ''
        then = min(moment, max(c.seen for c in seen))
        shades = sorted(c.shade for c in seen if c.began <= then <= c.seen)
        if not shades or any(c not in COLORS for c in shades) or len(set(shades)) != len(shades):
            return ''
        who = ' and '.join(shades) if len(shades) <= 2 else ', '.join(shades[:3]) + (
            ' and others' if len(shades) > 3 else '')
        return f'{who} near {place} around the time {event} ({(at-then)//1000}s ago)'

    def same_view(self, at, subjects, rooms=()):
        # This is a personal glimpse, not proof that two guests travelled
        # together or were alone. Never merge appearances from different frames.
        if not subjects:
            return ''
        for tick, place, colors in reversed(self.groups):
            if (not 0 <= at-tick < 65000 or rooms and place not in rooms or
                    not all(c in colors for c in subjects)):
                continue
            # Don't answer an ambiguous question with a group from spawn
            # after the player was seen elsewhere. A room in the question
            # can explicitly call that earlier sighting back to mind.
            if not rooms and any((recent := self.last_seen(c)) and recent.seen > tick
                                 and recent.room != place for c in subjects):
                continue
            ordered = list(dict.fromkeys([*subjects, *colors]))
            if len(ordered) == 2:
                together = ' and '.join(ordered) + ' both'
            else:
                together = ', '.join(ordered[:4]) + (' and others' if len(ordered) > 4 else '') + ' in view'
            return f'{together} near {place} ({(at-tick)//1000}s ago)'
        return ''

    @staticmethod
    def describe(c, at, present=False):
        age = max(0, (at-c.seen)//1000)
        duration = (c.seen-c.began)//1000
        when = 'in view' if present else f'{age}s ago'
        motion = ' ' + c.heading if c.heading else ''
        span = f' for {duration}s' if duration >= 2 else ''
        if c.together:
            span += ', moved alongside me'
        return f'{c.shade} at {c.room}{motion}{span} ({when})'

    def sightings(self, at, focus=(), limit=4, rooms=()):
        ordered = sorted((*self.visible.values(), *self.past),
                         key=lambda c: ((c.shade not in focus) + (c.room not in rooms),
                                        c.shade not in focus, -c.seen, c.began))
        notes = []
        distinct = set()
        for c in ordered:
            if not 0 <= at-c.seen < 65000 or (c.shade, c.room) in distinct:
                continue
            distinct.add((c.shade, c.room))
            notes.append(self.describe(c, at, any(c is x for x in self.visible.values())))
            if len(notes) >= limit:
                break
        return notes

    def camera_lead(self, at):
        """A remembered place to investigate. It supplies no target or report input."""
        for n, t, kind, text in reversed(self.screens):
            if n == self.meeting and 0 <= at-t <= 16500 and kind == 'camera_body':
                place = text.rpartition(' at ')[-1]
                if place in CAMERA_HALLS:
                    return place
        return ''

    def ballot_memory(self, vote):
        """An old sighting can inform a new route. It cannot grant a follow."""
        if vote not in COLORS or not self.meeting or not self.before_meeting:
            return ''
        note = f'I voted against {vote}'
        old = self.last_seen(vote)
        if (old and old.room and 0 <= self.before_meeting-old.seen < 15000 and
                vote not in self.contacts):
            note += f' (saw {vote} near {old.room} before the meeting)'
        return note

    def travel(self, at):
        visible = self.sightings(at, limit=3)
        nearby = [f'{name} {time}'.strip() for name, time in self.alarms.items()]
        clues = {}
        for n,t,kind,text in reversed(self.screens):
            if n == self.meeting and 0 <= at-t <= 16500 and kind in ('camera_body','camera_sight','vitals_change'):
                clues.setdefault(kind, text)
        return tuple(s for s in (self.motion + ' near ' + self.here, self.task, *nearby,
                                  *clues.values(), *visible) if s)

    def context(self, at, focus=(), rooms=(), alarms=()):
        # Use relative times at the start of discussion. A later statement is
        # still attributed to its speaker, never converted to an observation.
        focus = tuple(focus)
        people = {x.casefold() for x in focus if x}
        topics = {x.casefold() for x in (*rooms, *alarms)}
        if 'oxygen' in topics:
            topics.add('o2')
        def relevant(text, names=True):
            words = ' ' + ' '.join(re.findall(r'[a-z0-9]+', text.casefold())) + ' '
            return any(' ' + x + ' ' in words for x in (topics | people if names else topics))
        recent, older = [], []
        for n, speaker, text in self.heard:
            line = f'{speaker}: {text}'
            if n == self.meeting:
                recent.append(line)
            elif relevant(line):
                older.append(line)
        # The last four messages are already in view. Retrieve at most one
        # earlier quote, preferring the subject of the new question over a
        # passing mention of the same player. No votes or hidden facts.
        def quote_weight(line):
            speaker, _, text = line.partition(': ')
            tokens = set(re.findall(r'[a-z0-9]+', text.casefold()))
            return ((3 if focus and speaker == focus[0] and len(tokens) > 1 else 0)
                    + len(people & tokens) + int(relevant(text, names=False))
                    + (5 if admission(line) else 2 if _FIRST_PERSON_CLAIM.search(text) else 0))
        candidates = (line for line in reversed(recent[:-4]) if line not in recent[-4:]
                      and (relevant(line) or _FIRST_PERSON_CLAIM.search(line.partition(': ')[2])))
        earlier = max(candidates, key=quote_weight, default='')
        # Return a relevant older event alongside the latest two, sorted
        # by the time it happened. Never redetermine an old actor's color.
        clues = [(t, text) for t, text in self.events if 0 <= at-t < 90000]
        match = next((item for item in reversed(clues[:-2]) if relevant(item[1])), None)
        selected = [match] + clues[-2:] if match else clues[-3:]
        notices = [text for n, text in self.announcements if n < self.meeting and relevant(text)]
        previous = []
        for name in dict.fromkeys(focus):
            for ago in range(1, len(self.intervals)):
                c = self.last_seen(name, ago)
                if c:
                    previous.append(f'before meeting {self.meeting-ago}: {c.shade} near {c.room}')
                    break
        # Readings are independent of nearby contacts and public accusations.
        # A suit on a monitor does not establish who it was, cause of death,
        # or presence at the desk. Preserve which discussion it predates.
        screens = {}
        for key, kinds in (('my cameras',('camera_body','camera_sight','camera')),
                           ('my vitals',('vitals','vitals_change'))):
            rows = [(n,t,kind,text) for n,t,kind,text in reversed(self.screens) if kind in kinds and
                    0 <= at-t <= 125000 and n == self.meeting-1]
            if rows:
                if key == 'my cameras':
                    rows.sort(key=lambda x: (x[2]=='camera', not relevant(x[3]), x[2]!='camera_body'))
                reports = {}
                for _,tick,kind,text in rows:
                    if reports and kind == 'camera':
                        continue
                    reports.setdefault(text,f'{text} ({(at-tick)//1000}s ago)')
                screens[key] = list(reports.values())[:2 if key=='my cameras' else 1]
                if key == 'my vitals':
                    latest = next((s for s in reports if s.startswith('Vitals showed ')), None)
                    change = next((s for s in reports if s.startswith('New since ')), None)
                    screens[key] = [reports[s] for s in (latest, change) if s]
        earlier_reading = next((f'before meeting {n+1}: {text}' for n,t,kind,text in reversed(self.screens)
                                if self.meeting-4 <= n < self.meeting-1 and kind in ('camera_body','camera_sight')
                                and relevant(text)), '')
        if earlier_reading:
            screens['earlier monitor sighting'] = earlier_reading
        return {**screens, 'I saw': self.sightings(at, focus, limit=3, rooms=rooms),
                'meeting number': self.meeting, 'earlier sight': previous[:2],
                'events': [f'{max(0, (at-t)//1000)}s before meeting: {text}' for t, text in selected],
                'earlier announcements': notices[-1:], 'earlier meeting': older[-1:],
                'public chat': ([earlier] if earlier else []) + recent[-4:]}
