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

RED_NAMES = 'Names in red on your meeting screen (cause unknown): '
ALARMS = {3: 'reactor', 8: 'oxygen', 7: 'lights', 14: 'comms'}
CAMERA_HALLS = frozenset(('Admin corridor', 'MedBay corridor', 'Reactor junction', 'Navigation junction'))
ALARM_TOPIC = re.compile(r'\b(reactor|o2|oxygen|lights?|comm(?:s|unications)?)\b', re.I)


def alarm_name(text):
    match = ALARM_TOPIC.search(text)
    return _alarm(match[1].lower()) if match else ''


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
    near: bool = False
    together: bool = False


class PersonalMemory:
    def __init__(self):
        self.visible: dict[int, Contact] = {}
        self.past = deque(maxlen=32)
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
        self.last = 0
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
                any(a.get('system') in (3, 8) for a in v.get('alarms', ())) or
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

    def observe(self, v, room, color):
        tick = v['tick']
        if self.meeting and not self.last:
            self.past.clear()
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
        for person in v['nearby']:
            # Use only the observation surface for this recipient. A player ID
            # is an ephemeral key, never an identity to recover a lost color.
            actor = person['id']
            shade = color(person['color'])
            if actor < 0 or not shade or not person.get('visible', True):
                continue
            x, y, distance = person['x'], person['y'], person['distance']
            in_view.add(actor)
            old = self.visible.get(actor)
            if not old or old.shade != shade or old.room != room or tick-old.seen > 950:
                if old:
                    self.past.append(old)
                self.visible[actor] = Contact(shade, room, tick, tick, tick, x, y, distance,
                                             near=distance < 2)
                self.contacts[shade] = self.visible[actor]
                continue
            old.seen = tick
            self.contacts[shade] = old
            if tick-old.since < 360:
                continue
            dx, dy = x-old.x, y-old.y
            if hypot(dx, dy) < .34:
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
                if self.motion == 'walking' and distance <= 2 and old.near and tick-old.began > 2400:
                    old.together = True
            old.near = distance <= 2
            old.since, old.x, old.y, old.distance = tick, x, y, distance
        for actor in self.visible.keys() - in_view:
            self.past.append(self.visible.pop(actor))

    @staticmethod
    def describe(c, at, present=False):
        age = max(0, (at-c.seen)//1000)
        duration = (c.seen-c.began)//1000
        when = 'in view' if present else f'{age}s ago'
        motion = ' ' + c.heading if c.heading else ''
        span = f' for {duration}s' if duration >= 2 else ''
        if c.together:
            span += ' walked near me'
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
        earlier = next((line for line in reversed(recent[:-4]) if relevant(line)), '')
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
