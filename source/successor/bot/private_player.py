"""Independent Local participant. No global roster, shared memory or OS input."""
from __future__ import annotations

from collections import Counter, deque
from dataclasses import dataclass
from math import atan2, hypot, pi
import random

from private_classic import compose
from private_destinations import Approach, Context, Option, MeetingTrip, Proposal, WAYPOINTS as PLACES
from private_destinations import PLACES as LABELS, clean_plan, place_of, resolve
from private_council import Council
from private_memory import ALARMS
import private_maps as maps
from private_modes import ModePilot
from private_voice import mission, post_counters
from private_roles import Tactics, Clause, gap
from private_passives import PassiveChoices, viable_neighbour
from private_social import DebateMind, Notebook, Decision, ROOMS, color, sighting_room

ROUTES = {'to_task', 'to_alarm', 'follow', 'to_button', 'to_body', 'to_vent', 'roam', 'to_cams'}
MEETING = {'judge', 'meeting_select', 'ability_vote', 'revenge', 'messenger', 'medium_answer'}
DISCRETE = {'kill', 'double', 'pet', 'guide', 'protect', 'vanish', 'shift', 'sabotage',
            'vitals', 'track', 'report', 'emergency', 'appear', 'revert'}
BUSY = (1, 2, 6, 7, 12, 17, 21, 22, 23)
QUIET = (3, 4, 5, 10, 11, 13, 14)
DEVICES = (6, 11)
# The client's own panel types, as used by SkeldMinigame. An unrecognized
# type can support a location, never a guessed task name.
TASK_NAMES = {0:'scan', 1:'shields', 2:'fuel engines', 3:'chart course', 4:'start reactor',
              5:'card swipe', 6:'asteroids', 7:'upload data', 8:'inspect sample',
              9:'trash', 10:'trash', 11:'align engine', 12:'wires', 13:'calibrate distributor',
              14:'divert power', 15:'unlock manifolds', 18:'O2 filter', 21:'steering',
              22:'assemble artifact', 23:'sort samples', 24:'measure weather', 25:'enter ID code',
              26:'buy beverage', 27:'process data', 28:'run diagnostics', 29:'water plants',
              30:'monitor oxygen', 31:'store artifacts', 32:'fill canisters', 33:'fix weather node',
              34:'insert keys', 36:'scan boarding pass', 37:'open waterways', 38:'replace water jug',
              39:'repair drill', 40:'align telescope', 41:'record temperature', 42:'reboot wifi',
              43:'polish ruby', 44:'reset breakers', 45:'decontaminate', 46:'make burger',
              47:'unlock safe', 48:'sort records', 49:'put away pistols', 50:'fix shower',
              51:'clean toilet', 52:'dress mannequin', 53:'pick up towels', 54:'rewind tapes',
              55:'start fans', 56:'develop photos', 57:'get sword', 58:'put away rifles',
              60:'clean vent', 62:'build sandcastle', 63:'catch fish', 64:'collect shells',
              65:'lift weights', 66:'roast marshmallow', 67:'test frisbee', 68:'collect samples',
              69:'collect vegetables', 70:'hoist supplies', 71:'mine ores', 72:'polish gem',
              73:'replace parts', 74:'help critter', 75:'crank generator', 76:'fix antenna',
              77:'tune radio', 79:'extract fuel', 80:'monitor mushroom', 81:'play videogame'}
# These extensions are meaningful only on an identified Submerged ship.
SUB_TASKS = {128:'plug leaks', 129:'spot whale shark', 130:'microwave lunch', 131:'reshelve books',
             132:'record nav beacon data', 133:'mop puddles', 134:'oxygenate sea plants',
             135:'clear urchins', 136:'shoot depth charges', 137:'diagnose elevators',
             139:'purchase breakfast', 140:'reconnect piping', 141:'clean glass',
             142:'identify specimen', 143:'start submersible', 144:'track manta ray',
             145:'dispense water', 146:'steady heartbeat', 147:'feed pet fish', 148:'sort scuba gear',
             149:'cycle reactor', 150:'reset breakers', 151:'locate volcanic activity'}
# First public junction outside each Skeld room, including the south
# corridor as the nearest way out of the usual cafeteria spawn.
EXITS = {1: 17, 2: 17, 3: 16, 4: 16, 5: 18, 6: 17, 7: 23, 8: 18,
         9: 19, 10: 20, 11: 16, 12: 22, 13: 16, 14: 19}


@dataclass
class Request:
    decision: Decision
    life: int
    rule: Clause | None
    target: int
    point: tuple[float, float]
    room: str
    recorded: bool = False
    model: bool = False
    changed: bool = False
    walked: bool = False
    workplace: str = ''
    work: str = ''
    report: tuple[int, str, str] | None = None


class Player(Tactics, PassiveChoices):
    """A new round or owner discards even the old RNG and any model requests."""
    def __init__(self, slot, language):
        self.slot = slot
        self.language = language
        self.key = self.role_key = self.life = None
        self.pending = {}
        self.warning = ''
        self.played = self.playing = False
        self.metrics = Counter()
        self.walk_sample = self.arrival_heading = None
        self.paused = False
        self.last_seq = 0
        self.revision = 0
        self.retired = False
        self.incidents = deque(maxlen=6)
        self.route_receipt = None
        self.next_preview = 0
        self.panel_visit = None
        self.opening = None
        self.return_ready = None
        self.trip: MeetingTrip | None = None
        self.reflection: Approach | None = None

    def retire(self, pause=False):
        self.panel_visit = None
        self.walk_sample = self.arrival_heading = None
        self.monitor_until = 0
        self.opening = None
        self.trip = self.reflection = None
        if self.key and self.debate:
            self.debate.next_plan = None
        self.private_goal = self.last_trip_result = ''
        self.language.cancel(self.slot)
        self.paused = pause
        if not pause:
            self.retired = True
            self.pending.clear()
            self.key = self.role_key = self.life = None
            self.book = self.debate = self.council = self.v = self.p = self.s = None
            for field in ('partners', 'clues', 'signs', 'near', 'enemies', 'witnesses', 'marked',
                          'allies', 'danger', 'good', 'cues', 'vitals', 'visited', 'farm'):
                if getattr(self, field, None):
                    getattr(self, field).clear()

    def _fresh(self, frame, key):
        self.retire()
        self.key = key
        self.warning = ''
        self.retired = self.played = self.playing = False
        self.rng = random.Random()
        # A small, stable preference for which side of the ship to clear
        # first. Previewing a walk never rerolls a decision.
        self.task_bias = self.rng.uniform(-1.65, 1.65), self.rng.uniform(-1.65, 1.65)
        self.last_seq = self.revision = self.meetings = 0
        self.in_meeting = False
        self.last_meeting = self.last_call = 0
        self.sabotaged = 0
        self.next_camera = 0
        self.previous_disruption = self.last_disruption = 0
        self.previous_target = self.last_target = -1
        self.last_position = None
        self.confirmed_kills = 0
        self.first_possible = True
        self.remembered_allies = set()
        self.last_sabotage = self.last_stopped = self.last_known = 0
        self.pilot = ModePilot()
        self.book = Notebook(key)
        self.debate = DebateMind(self.book, self.language, self.rng)
        self.journeys = deque(maxlen=6)
        self.floor_visits = deque(maxlen=28)
        self.metrics.clear()
        self.walk_sample = self.arrival_heading = None
        self._role_reset()

    def _role_reset(self):
        self._keypad_watch = None
        self.language.cancel(self.slot)
        self.trip = self.reflection = None
        self.debate.next_plan = None
        self.book.interrupted_walk = ''
        self.last_trip_result = self.private_goal = self.debate.earlier_plan = self.debate.current_plan = ''
        self.item = ''
        self.cycled_recipes = set()
        self.lantern_until = 0
        self.patrol = {}
        self.prices = {'kill': 5, 'shift': 10, 'vent': 20, 'sabotage': 15}
        self.last_purchase = None
        self.last_cues = set()
        self.observing = -1
        self.observing_since = 0
        self.partners = set()
        self.witnesses = set()
        self.farm = deque(maxlen=24)
        self.shop_visit = False
        self.shop_offers = set()
        self.shop_next = self.shop_at = 0
        self.last_spend = None
        self.orders_seen = set()
        self.clues = {}
        self.vitals = self.track = None
        self.fresh_death = -10000
        self.previous_target = self.last_target = -1
        self.vents_used = set()
        self.instruments = set()
        self.ghost_targets = set()
        self.next_protection = self.haunter_dodge = 0
        self.reset_sequence()
        self.fresh_effects()
        self.life = None
        self.mode_changed = True

    def _phase(self):
        self._keypad_watch = None
        self.walk_sample = self.arrival_heading = None
        self.monitor_until = 0
        self.last_trip_result = ''
        self.vitals = None
        self.fresh_death = -10000
        self.opening = self.reflection = None
        self.return_ready = None
        self.language.cancel(self.slot)
        self.next_preview = 0
        self.panel_visit = None
        self.council = Council()
        self.previous_target = self.last_target
        self.last_target, self.last_action, self.last_verb = -1, 0, ''
        self.casts = Counter()
        self.issued = Counter()
        self.visited = self.ghost_targets.copy()
        self.rooms_used = set()
        self.switched_at = set()
        self.orders = set()
        self.simon_marked = False
        self.order_baseline = None
        self.order_hit_sent = False
        self.aim = self.point = None
        self.prepared = None
        self.benefit = False
        self.retry = Counter()
        self.roam_retry = 0
        self.outage_since = {}
        self.examinations = set()
        self.report_delay = self.rng.randint(180, 800)
        self.recheck_alarm_until = 0
        self.trail_until = 0
        self.breakaway = 0
        self.failures = Counter()
        self.focus = None
        self.panel_visit = None
        self.wait_until = self.vent_until = self.vent_ready = 0
        self.vent_position = None
        self.stuck = False
        self.life = self.v['life']
        self.opened = self.now
        self.debate.retire(self.slot)
        if self.trip:
            if (self.in_meeting and not self.v['meeting'] and self._same_trip() and
                    self.trip.life is None and not self.v['dead']):
                self.trip.life = self.life
                self.language.decisions.stats['plans_resumed'] += 1
            else:
                self._end_trip('interrupted')
        if self.v['meeting'] and not self.in_meeting:
            self.debate.confirmed_vote = ''
            if self.private_goal:
                self.debate.earlier_plan = self.private_goal
                self.private_goal = ''
            if not self.v['dead']:
                self.book.discussion(self.v['meeting'])
            else:
                # A later revival must not relabel an older choice as the last one.
                self.book.memory.my_ballot = None
            self.meetings += 1
            self.metrics['meetings'] += 1
        if not self.v['meeting'] and self.in_meeting:
            if self.item == 'proxy':
                self.item = ''
            self.fresh_effects()
            self.last_meeting = self.now
            # The host seats everyone for a meeting. A pre-report field
            # position cannot anchor the first fresh view on return. Keep
            # the jump check active for all subsequent observations, and
            # never excuse a jump for an action still in progress.
            if not self.current:
                self.last_position = None
            self.book.report = None
            self.book.bodies.clear()
            self.book.associations.clear()
            self.book.earlier_at_scene.clear()
            for k in list(self.book.guesses):
                self.book.guesses[k] *= .45
        self.in_meeting = bool(self.v['meeting'])
        self.mode_changed = False

    def _task_panel(self, d):
        if d.kind != 'task':
            return
        progress = next((s for s in self.details['tasks']
                         if s['id'] == d.target and s['stage'] == d.number), None)
        item = next((t for t in self.v['tasks'] if t['id'] == d.target and not t['done']), None)
        if not progress or not item or not 0 <= progress['stop'] < len(item['stops']):
            return
        index = progress['stop']
        s = item['stops'][index]
        if s['reachable']:
            return index, item, s

    def _assignment_name(self, item):
        code = item.get('type') if item else None
        if type(code) is not int:
            return ''
        if item.get('submerged'):
            field = self.v.get('field') or {}
            return (SUB_TASKS.get(code, '') if field.get('provider') == 'Submerged' and
                    field.get('map') == item.get('map') == 6 else '')
        return TASK_NAMES.get(code, '')

    def _panel_option(self, d, index, item, station):
        field = maps.dynamic(self.v)
        place, site = station['room'], ''
        if field:
            point = maps.at_station(field, station)
            # Unlabelled custom stations remain usable by proximity. Never
            # infer they are a named room on a different ship.
            place, site = (point['id'], maps.label(point)) if point else (0, '')
        return Option('to_task', d.target, d.number, index, place, station['x'], station['y'],
                      console=station.get('id', -1), label=self._assignment_name(item), site=site)

    def _bound_panel(self, d):
        panel = self._task_panel(d)
        if panel:
            index, item, s = panel
            if 'x' in s and 'y' in s and 'id' in s:
                return self._panel_option(d, index, item, s)

    def _workplace(self, d):
        # A console may be usable from the corridor. Pin its room while
        # the selected stage still exists, before a receipt advances it.
        if d.kind == 'task':
            panel = self._task_panel(d)
            if panel and (field := maps.dynamic(self.v)):
                point = maps.at_station(field, panel[2])
                return maps.label(point) if point else ''
            room = panel[2]['room'] if panel else None
            return ROOMS[room] if type(room) is int and 0 < room < len(ROOMS) else ''
        if d.kind == 'repair':
            index = d.number
            item = next((a for a in self.v['alarms'] if a['system'] == d.target), None)
        else:
            return ''
        if not item or not 0 <= index < len(item['stops']):
            return ''
        station = item['stops'][index]
        if field := maps.dynamic(self.v):
            point = maps.at_station(field, station)
            return maps.label(point) if point and station['reachable'] else ''
        room = station['room']
        if station['reachable'] and type(room) is int and 0 < room < len(ROOMS):
            return ROOMS[room]
        return ''

    def queued(self, d, action_id):
        self.arrival_heading = None
        self.opening = None
        self.language.routes.depart(self.slot, d.kind, d.target, action_id, stage=d.number,
                                     panel=self._bound_panel(d) if d.kind == 'task' else None)
        if self.trip and self.route_receipt and self.route_receipt.get('after_vote') and d.kind in ('roam', 'to_task', 'to_cams', 'follow'):
            if action_id:
                self.trip.action = action_id
                self.trip.via = self.route_receipt['via']
                self.language.decisions.stats['plan_legs'] += 1
            else:
                self._end_trip('declined')
        if action_id:
            route = self.route_receipt or {}
            reported = None
            if d.kind == 'report':
                # Pin the selected visible body. Another body in the same
                # view must not overwrite the reporter's own account.
                body = next((b for b in self.v['bodies'] if b['index'] == d.target), None)
                if body is not None:
                    reported = self.now, sighting_room(self.v, body, self.book.room), color(body['color'])
                    self.book.report = reported
            if d.kind == 'watch_cams':
                self.monitor_until = 0
                self.next_camera = self.now + self.rng.randint(42000, 79000)
            workplace = self._workplace(d)
            work = ''
            if workplace and d.kind == 'task':
                panel = next((t for t in self.v['tasks'] if t['id'] == d.target and not t['done']), None)
                work = self._assignment_name(panel)
            elif workplace and d.kind == 'repair' and type(d.target) is int and d.target in ALARMS:
                # Capture the console before the alarm clears. The receipt still
                # has to confirm my own action before it enters my memory.
                work = ALARMS[d.target] + ' repair'
            self.pending[action_id] = Request(d, self.life, self.intent, self.subject,
                (self.v['x'], self.v['y']), self.v['area'],
                model=route.get('source') == 'model', changed=bool(route.get('changed')),
                workplace=workplace, work=work, report=reported)
            if len(self.pending) > 60:
                del self.pending[next(iter(self.pending))]
        elif d.kind == 'vote':
            self.debate.sent_vote = False

    def _record(self, request, tick):
        if 'order-hit' in self.orders and request.decision.kind in ('kill', 'double'):
            self.order_hit_sent = True
        d, c, target = request.decision, request.rule, request.target
        request.recorded = True
        if self.role == 'Generator' and d.kind in self.prices:
            self.last_purchase = (d.kind, tick)
        if d.kind == 'sabotage':
            self.last_sabotage = tick
        if d.kind == 'vent':
            self.vents_used.add(d.target)
        if d.kind == 'emergency':
            self.last_call = tick
        if d.kind == 'report' and self.role == 'Coroner':
            for body in self.v['bodies']:
                if body['index'] == d.target:
                    self.examinations.add((body['color'], round(body['x'], 1), round(body['y'], 1)))
        if d.kind.startswith('role_') or d.kind in MEETING:
            self.council.record(d)
        if d.kind == 'roam':
            self.journeys.append(d.target)
        if d.kind == 'to_cams':
            self.journeys.append(11)
        if c is None or d.kind in ROUTES or d.kind == 'cancel':
            return
        self.issued[c] += 1
        if self.role == 'Adventurer' and c.trigger == 'item':
            if self.item == 'lantern':
                # Its removal is delayed by a configurable 1–60 seconds.
                self.lantern_until = tick + 61000
            self.item = ''
        if self.role == 'Adventurer' and c.trigger == 'recipe':
            self.cycled_recipes.update(x for x in self.cues if x.startswith('recipe-'))
        self.casts[c.verb] = tick
        self.last_action = tick
        self.last_verb = c.verb
        self.point = request.point
        self.record_sequence(c, d, target, tick)
        if target >= 0:
            self.last_target = target
            self.visited.add(target)
            if d.kind == 'protect' and self.role in ('Shade', 'Facilitator'):
                # A sent mark is an attempt. No claim that a book was received.
                self.ghost_targets.add(target)
            if d.kind == 'protect' and self.role == 'MeetingAngel':
                self.next_protection = self.meetings + 2  # Default spacing. EHR enforces the configured interval.
            if self.role in ('Follower', 'Romantic') and not self.partners:
                self.partners.add(target)
        if c.trigger in ('room', 'mix'):
            self.rooms_used.add(request.room)
        if self.role == 'Chemist' and c.trigger == 'recipe':
            self.switched_at.add(request.room)
        if self.role == 'Farmer' and d.kind == 'pet':
            if c.trigger == 'earned':
                # Remember our own sowing attempt, never the host's seed list.
                self.farm.append((self.meetings, request.point))
            elif c.trigger == 'harvest':
                selected = self.ripe_seed()
                if selected:
                    self.farm.remove(selected)
        if self.role == 'Dad' and c.trigger == 'warning' and d.kind == 'vent':
            self.last_spend = (self.p['charges'], self.s['done'], self.meetings)
        if self.role == 'Bargainer' and c.verb == 'shop':
            self.shop_offers.update(x for x in self.cues if x.startswith('offer-'))
        if c.trigger == 'aim':
            self.aim = self.point
        elif c.trigger == 'lined':
            self.aim = None

    def _consume(self, events):
        for e in events:
            if e['id'] <= self.last_seq:
                continue
            self.last_seq = e['id']
            outcome, kind, detail, tick = e['outcome'], e['kind'], e['detail'], e['tick']
            request = self.pending.get(e['action'])
            if (request and request.life == self.life and kind == request.decision.kind and
                    (kind in ('task','roam') or request.model and kind == 'to_task')):
                self.language.routes.finish_stop(self.slot, e['action'], kind, outcome, detail)
            if (request and self.trip and self.trip.action == e['action'] and self.trip.life == request.life
                    and self._same_trip() and kind == request.decision.kind):
                if outcome == 'confirmed' and detail == 'arrival':
                    if self.trip.via:
                        self.trip.approached = True
                        self.trip.action = 0
                        self.language.decisions.stats['plan_approaches'] += 1
                    else:
                        self._end_trip('arrived')
                elif outcome in ('blocked', 'expired', 'cancelled', 'unknown', 'confirmed'):
                    self._end_trip('interrupted')
            if outcome == 'confirmed':
                self.metrics[kind] += 1
                if (request and request.life == self.life and request.decision.kind == kind == 'report'
                        and detail == 'reporter' and request.report and self.book):
                    # A second body can come into view between pressing
                    # Report and the meeting. Recall the one I selected.
                    self.book.report = request.report
                if (request and request.life == self.life and request.decision.kind == kind == 'chat'
                        and self.book and self.debate):
                    speaker = self.debate.names.get(self.key[-1], '')
                    memory = self.book.memory
                    self.language.decisions.stats.update(post_counters(speaker, request.decision.text, memory))
                    memory.public(speaker, request.decision.text)
                    self.book.stories.append((self.book.memory.meeting, request.decision.text))
                    self.language.decisions.stats['own_posts_confirmed'] += 1
                if (request and request.life == self.life and request.decision.kind == kind == 'vote'
                        and self.debate and self.debate.sent_vote):
                    selected = request.decision.target
                    self.debate.confirmed_vote = 'Skip' if selected == 253 else self.debate.names.get(selected, '')
                    if self.book and self.debate.confirmed_vote and self.book.memory.meeting:
                        self.book.memory.my_ballot = self.book.memory.meeting, self.debate.confirmed_vote
                if (request and request.life == self.life and kind in ('task', 'repair') and
                        request.decision.kind == kind):
                    self.book.last_work = tick, request.workplace, request.work or kind
                    if kind == 'task':
                        self.book.completed_tasks.append(self.book.last_work)
                    place = ' by ' + request.workplace if request.workplace else ''
                    self.book.memory.events.append((tick, (request.work or kind) + ' done' + place))
                if request and request.model:
                    if kind == 'move' and not request.walked:
                        request.walked = True
                        self.metrics['model_walks'] += 1
                        self.metrics['changed_walks'] += int(request.changed)
                    if kind == request.decision.kind and detail == 'arrival':
                        self.metrics['model_arrivals'] += 1
                if kind == 'move' and self.last_meeting and tick >= self.last_meeting:
                    self.metrics['after_meeting'] += 1
                if kind == 'kill':
                    self.confirmed_kills += 1
                    self.book.last_kill = tick
                    self.book.no_report_until = tick + 13000
            if request and request.life == self.life and kind in ('roam', 'move', 'transit'):
                self.pilot.route_feedback(tick, outcome, detail)
            if kind == 'transit' and outcome == 'confirmed':
                self.last_position = None
            # These are intermediate steps in a single journey. Their
            # receipts never complete the player's actual objective.
            if not request or kind in ('move', 'replan', 'door', 'transit'):
                continue
            d = request.decision
            if request.life == self.life:
                if request.model and d.kind == kind and kind in ROUTES:
                    if outcome == 'confirmed' and detail == 'arrival':
                        self.last_trip_result = 'Previous walk reached its destination'
                    elif outcome in ('blocked', 'cancelled', 'expired', 'unknown'):
                        self.last_trip_result = 'Previous walk ended without a confirmed arrival'
                if outcome in ('sent', 'requested', 'planned', 'opened') and not request.recorded:
                    self._record(request, tick)
                if (outcome == 'confirmed' and self.role == 'Simon' and d.kind == 'kill' and
                        kind in ('target-ability', 'attack') and request.rule and request.rule.verb == 'hit'):
                    self.simon_marked = True
                if outcome in ('blocked', 'expired', 'cancelled'):
                    path = d.kind in ROUTES
                    if outcome == 'blocked':
                        self.failures[d] += 1
                    self.retry[d] = tick + (22000 if path and outcome == 'blocked' else
                                           9000 if self.failures[d] >= 3 else 650)
                    field = ((self.v or {}).get('field') or {}) if d.kind == 'roam' else {}
                    goals = (field.get('cue') or {}).get('goals', ())
                    urgent_walk = d.kind == 'to_alarm' or any(q['place'] == d.target for q in goals)
                    # An inaccessible patch can make every room fail. Avoid
                    # cycling through the entire map while waiting for a door.
                    if (outcome == 'blocked' and detail == 'no-floor-route' and
                            d.kind == 'roam' and not goals and field.get('mode') == 'Standard'):
                        self.roam_retry = tick + 1200
                    if urgent_walk and outcome == 'blocked':
                        # An elevator or corridor can clear during a timed
                        # objective. Retry a blocked walk only after a pause.
                        # Never replay an interaction or an uncertain command.
                        self.retry[d] = tick + (1500, 3000, 6000, 9000)[min(self.failures[d], 4) - 1]
                    if (d.kind in ('to_alarm', 'repair') and d.target in (3, 8, 21, 58) and outcome == 'cancelled'
                            and detail in ('objective', 'observation')):
                        # One O2 panel clearing can replace element zero in
                        # the guest's public list. Do not begin a task while
                        # the old route is retiring. Keep the retry limit.
                        self.recheck_alarm_until = tick + 850
                    if d.kind == 'vote' and not request.recorded:
                        self.debate.sent_vote = False
                    if self.focus == d and path:
                        self.focus = None
                if outcome == 'unknown':
                    # Receipt loss never arms a second attempt. The managed
                    # client fences the same operation through the rest of this life.
                    self.retry[d] = 2**62
                    self.metrics['unconfirmed'] += 1
                if outcome == 'confirmed':
                    if (self.role == 'SnowdownPlayer' and d.kind == kind == 'vanish' and
                            detail == 'snowball-thrown' and request.life == self.life):
                        self.pilot.snow_space_until = tick + self.rng.randint(650, 1430)
                    if self.role == 'SnowdownPlayer' and d.kind == kind == 'pet':
                        self.pilot.snow_capacity += int(detail == 'capacity-up')
                        self.pilot.snow_speed += int(detail == 'pickup-faster')
                    if d.kind == kind == 'to_cams' and detail == 'arrival' and request.life == self.life:
                        self.monitor_until = tick + 2600
                    if d.kind == kind == 'sabotage' and detail == 'alarm-active':
                        self.sabotaged += 1
                        self.previous_disruption, self.last_disruption = self.last_disruption, d.target
                    if (d.kind == kind == 'repair' and d.target in (14, 58) and
                            detail == 'keypad-accepted'):
                        self._keypad_watch = d.target, d.number, tick + 12000
                    if kind == 'investigation' and detail == 'trail-recorded':
                        self.trail_until = tick + 22000
                    if d.kind in ROUTES:
                        self.focus = None
                        if d.kind == kind == 'roam' and detail == 'arrival':
                            self._remember_arrival(d, tick)
                            self.wait_until = tick + self._room_pause(d.target)
                    if d.kind in ('pet', 'kill') and self.role == 'Medic':
                        self.metrics['personal_effect'] += int(detail in ('own-resource', 'visible-sign'))
            if outcome in ('blocked', 'expired', 'cancelled', 'unknown', 'confirmed', 'local-stage'):
                self.pending.pop(e['action'], None)

    def allowed(self, d):
        if (not d or self.retry[d] > self.now or d.kind in self.details['awaiting'] or
                d.kind == 'roam' and self.roam_retry > self.now):
            return False
        if self.role == 'Generator' and d.kind in self.prices and (
                any(verb in self.prices for verb in self.details['awaiting']) or
                self.last_purchase and self.now - self.last_purchase[1] < 1100):
            return False
        if d.kind in ('kill', 'double') and set(self.details['awaiting']) & {'kill', 'double'}:
            return False
        if any(x['target'] == d.target and (x['kind'] == d.kind or {d.kind, x['kind']} == {'kill', 'double'})
               for x in self.details['uncertain']):
            return False
        return not any(not r.recorded and r.life == self.life and r.decision == d for r in self.pending.values())

    def settle(self):
        w = self.v['walk']
        return (w is not None and w['stable'] >= 10 and w['duration_ms'] >= 250 and w['queue'] <= 1 and
                not self.v['activity']['moving'])

    def navigate(self, d, priority):
        if not self.allowed(d):
            return
        if self.current:
            if (d.kind, d.target, d.number) == (self.current['kind'], self.current['target'], self.current['number']):
                return
            if self.current['state'] == 'interacting' or priority <= self.priority:
                return
        self.focus = d
        self.priority = priority
        return d

    def find_body(self, ability=False):
        if (self.v['dead'] or not self.p['report'] or 'no_report' in self.flags or
                not self.v['bodies'] or self.v['in_vent'] or self.role == 'KillingMachine'):
            return
        if not ability and self.hostile and self.book.no_report_until > self.now:
            return
        if ability and (self.role in ('Cleaner', 'Medusa') and not self.ready_attack or
                        self.role == 'Vulture' and not self.available):
            return
        for body in sorted(self.v['bodies'], key=lambda b: gap(self.v, b)):
            key = body['color'], round(body['x'], 1), round(body['y'], 1)
            if key in self.examinations:
                continue
            # Separate witnesses react independently. If another player
            # reports in the meantime, we never queue an obsolete report.
            if body['reachable'] and not ability and key in self.book.bodies:
                if self.now - self.book.bodies[key][0] < self.report_delay:
                    continue
            i = body['index']
            result = Decision('report', i) if body['reachable'] else Decision('to_body', i)
            if self.allowed(result):
                return result

    def call(self):
        if (self.v['dead'] or self.alarm or not self.p['report'] or self.v['button'] is None or
                self.last_call and ('emergency' not in self.flags or self.now - self.last_call < 90000) or
                self.elapsed < 13000 or self.role == 'KillingMachine'):
            return
        return Decision('emergency' if self.v['button']['reachable'] else 'to_button')

    def vent(self, why):
        if (not self.p['vent'] or self.constrained or self.s['blocked'] or self.now < self.details['vent_at'] or
                self.v['dead'] or 'risk' in self.flags and why not in ('renew', 'ignite', 'escape')):
            return
        vents = sorted(self.v['vents'], key=lambda p: (p['id'] in self.vents_used and why == 'fresh_vent',
                                                        gap(self.v, p)))
        if self.role == 'Dad':
            known = [p for p in vents if 'dad-vent-' + str(p['id']) in self.cues]
            if len(known) != 1:
                return
            if why == 'warning':
                if known[0]['reachable'] and 'dad-buy' not in self.cues:
                    return
                vents = known
            else:
                vents = [p for p in vents if p is not known[0]]
        for p in vents:
            if why == 'fresh_vent' and p['id'] in self.vents_used:
                continue
            d = Decision('vent' if p['reachable'] else 'to_vent', p['id'])
            if (p['reachable'] and not p['allowed'] or not self.allowed(d) or
                    (why == 'escape' and gap(self.v, p) > 2.1)):
                continue
            if why not in ('renew', 'ignite', 'supply', 'fresh_vent', 'rampage', 'interval', 'objective',
                           'marked', 'warning', 'craft') and gap(self.v, p) > 5:
                continue
            return d

    def leave_vent(self):
        here = self.v['inside']
        if here < 0:
            return
        # A first inside observation can precede the end of the entry
        # animation. An alarm may shorten hiding, never the transition.
        # Use this player's view clock, including on a delayed entry.
        if here != self.vent_position:
            entering = self.vent_position is None
            self.vent_position = here
            self.vent_ready = self.now + (1250 if entering else 450)
            self.vent_until = self.now + 1850 if entering else 0
        if self.now < self.vent_ready or self.v['activity']['pending'] or (
                set(self.details['awaiting']) & {'vent', 'vent_move', 'exit_vent'}):
            return
        if self.now < self.vent_until and not self.alarm:
            if ('no_tunnel' not in self.flags and self.policy.approach in ('stealth', 'travel') and
                    self.vent_until - self.now < 1050 and self.vent_until - self.now > 400):
                vent = next((q for q in self.v['vents'] if q['id'] == here), None)
                if vent and vent['links']:
                    self.vent_until = self.vent_ready = self.now + 450
                    return Decision('vent_move', self.rng.choice(vent['links']))
            return
        return Decision('exit_vent', here)

    def divert(self, special=False):
        if (not self.p['sabotage'] or not self.v['can_sabotage'] or self.alarm or self.constrained or
                'no_sabotage' in self.flags or self.v['in_vent']):
            return
        if self.role == 'Generator' and not self.v['dead'] and (
                self.p['charges'] < self.prices['kill'] + self.prices['sabotage'] or self.p['shifted']):
            return
        urgent = not special and ('crew-close' in self.cues and 'progress' in self.flags or
                                  self.now - self.flash_at < 4800 and 'Bluetooth' in self.p['modifiers'])
        if not special:
            if (not self.hostile or self.role in ('KillingMachine', 'Inhibitor', 'Wiper', 'Magician', 'Chemist',
                    'WeaponMaster', 'RouleteGrandeur', 'Hookshot', 'Sprayer') or
                    self.role == 'Bargainer' and 'in-shop' in self.cues or
                    self.elapsed < (7600 if urgent or self.role == 'Saboteur' or 'dark_kill' in self.flags else
                                    14500 + (self.v['player'] * 1900) % 8200) or
                    self.last_sabotage and self.now - self.last_sabotage < (24000 if urgent else 38000)):
                return
        # Darkness gives cover near a witness. Away from others, interrupt
        # task information instead. Remember only our own observed effects.
        if urgent:
            systems = (14, 7, 8, 3)
        elif 'dark_kill' in self.flags:
            systems = (7, 14)
        elif not self.sabotaged:
            systems = (7, 14) if self.enemies else (14, 7)
        elif (self.sabotaged == 1 and (self.v.get('field') or {}).get('provider') == 'Submerged'
              and self.details['sabotages'] & (1 << 8) and not self.v['dead'] and not self.enemies):
            # Draw separated players to the two dispensers after the first
            # diversion. We will have to reach one as well.
            systems = (8, 3, 7, 14)
        elif self.sabotaged == 1:
            systems = (14, 7, 3, 8) if self.last_disruption == 7 else (7, 14, 8, 3)
        else:
            # Draw traffic away from our side of the ship. After a repair,
            # change the problem instead of repeating the same countdown.
            west = self.last_disruption == 8 or self.last_disruption != 3 and self.v['x'] >= 3
            systems = (3, 8, 7, 14) if west else (8, 3, 14, 7)
        # Compare the actual systems after resolving this map's controls.
        # For instance The Fungle has no oxygen countdown. Falling back to
        # Reactor there should not loop forever after a successful repair.
        ranked = []
        for system in systems:
            if system == 3:
                system = next((n for n in (58, 21, 3) if self.details['sabotages'] & (1 << n)), 3)
            if system == 7 and self.details['sabotages'] & (1 << 57) and not self.details['sabotages'] & (1 << 7):
                system = 57
            d = Decision('sabotage', system)
            if self.details['sabotages'] & (1 << system) and self.allowed(d):
                if urgent or special or self.sabotaged < 2 or 'dark_kill' in self.flags:
                    return d
                recency = 2 if system == self.last_disruption else int(system == self.previous_disruption)
                ranked.append((recency, d))
        if ranked:
            return min(ranked, key=lambda pair: pair[0])[1]

    def _watching_keypad(self):
        # A confirmed half of a paired code can expire before the other
        # console is reached. Hold this end for one window. Never retain
        # digits or infer the other guest's position or intentions.
        if self._keypad_watch is None:
            return False
        system, index, until = self._keypad_watch
        if (self.now < until and not self.v['dead'] and not self.hostile and not self.v['in_vent']
                and not (self.alarm & {3, 8, 21, 58} - {system})):
            for alert in self.v['alarms']:
                if (alert['system'] == system and alert.get('keypad') and
                        0 <= index < len(alert['stops'])):
                    stop = alert['stops'][index]
                    if (stop['reachable'] and stop.get('id') in (0, 1) and
                            stop['id'] == alert.get('solved_here')):
                        return True
        self._keypad_watch = None
        return False

    def mask_alarm(self):
        # Submerged shows a personal arrow on the current deck. Every living
        # player, including an impostor, must get their own mask.
        field = self.v.get('field') or {}
        if (self.v['dead'] or self.v['in_vent'] or field.get('map') != 6 or
                field.get('provider') != 'Submerged'):
            return
        return next((a for a in self.v['alarms'] if a['system'] == 130 and
                     a['state'] == 0 and a['remaining'] > 0), None)

    def personal_mask(self, alert=None):
        alert = alert or self.mask_alarm()
        if not alert:
            return
        choices = []
        for i, station in enumerate(alert['stops']):
            if self.s['restricted'] and self.s['restricted'] == station['room']:
                continue
            if (self.v['y'] > -6.19) != (station['y'] > -6.19):
                continue
            d = Decision('repair' if station['reachable'] else 'to_alarm', 130, i)
            if self.allowed(d):
                choices.append((not station['reachable'], gap(self.v, station), i, d))
        return min(choices)[-1] if choices else None

    def repair(self):
        if (self.v['dead'] or self.hostile and not (self.role == 'Rogue' and 'rogue-repair' in self.cues)
                or self.role in ('God', 'Arsonist') or self.v['in_vent']):
            return
        ranked = []
        for alert in self.v['alarms']:
            system = alert['system']
            if system == 130:
                continue
            if system in (7, 14) and 'no_utilities' in self.flags:
                continue
            paired = bool(alert.get('keypad')) and system in (14, 58)
            for index, station in enumerate(alert['stops']):
                if paired and (station.get('id') not in (0, 1) or alert.get('solved_here') == station['id']):
                    continue
                if self.s['restricted'] and self.s['restricted'] == station['room']:
                    continue
                if (system in (3, 21) and station.get('id') in (0, 1) and
                        station['id'] == self.details.get('busy_scanner', -1)):
                    # This guest recently saw somebody there while the
                    # public display showed one hand and still shows one.
                    continue
                dist = gap(self.v, station)
                if system in (7, 14) and dist > 8 and self.policy.approach != 'fix' and self.role != 'Technician':
                    # Prefer nearby workers. If the public alarm persists, let
                    # other crew respond in stages, even in a very small room.
                    # Each guest times its own observation, never another
                    # player's route, role or death.
                    player = self.v['player']
                    elapsed = self.now - self.outage_since.get(system, self.now)
                    # Rotating pairs need two people within one code window.
                    # Let distant backups start sooner, using only this suit's
                    # own clock. Single-panel outages keep their usual pacing.
                    delay = 2400 + 525 * player if paired else 8000 + 1200 * player
                    backup = self.objective.friendly and elapsed >= delay
                    if (player % 3 or self.objective.task_focus) and not backup:
                        continue
                bias = (self.v['player'] + self.meetings) % 2
                if (system in (3, 8, 21, 58) or paired) and len(alert['stops']) == 2:
                    if system == 3 and self.v.get('field', {}).get('skeld', True):
                        # From the far side of the ship, straight-line distance
                        # understates the detour across Reactor. Favour the
                        # scanner on our approach from the upper or lower engine.
                        # Keep the individual split when entering from the middle.
                        a, b = alert['stops']
                        y = self.v['y']
                        if (a['y'] != b['y'] and self.v['x'] > max(a['x'], b['x']) + 6 and
                                (y > max(a['y'], b['y']) or y < min(a['y'], b['y']))):
                            bias = int(abs(y - b['y']) < abs(y - a['y']))
                    # A preference for the other console must not make us
                    # walk away from a usable panel as the clock runs down.
                    if 0 < alert['remaining'] <= 7 and station['reachable']:
                        dist -= 12
                    else:
                        # Spread out while there is time. A visible player
                        # near a console is a hint, never proof of repair.
                        if index != bias:
                            dist += 8 if system in (3, 21) or paired else 4.5
                        if paired and station['reachable']:
                            dist -= 10
                        elif paired and any(q.get('visible', True) and gap(q, station) < 1.35
                                            for q in self.v['nearby']):
                            dist += 7
                        if system == 8 and alert['remaining'] > 10 and not station['reachable']:
                            if any(q.get('visible', True) and gap(q, station) < 1.45 for q in self.v['nearby']):
                                dist += 5.
                kind = 'repair' if station['reachable'] else 'to_alarm'
                d = Decision(kind, system, index)
                if self.allowed(d) and (system != 7 or kind == 'to_alarm' or alert['state'] > 0):
                    ranked.append((int(system not in (3, 8, 21, 58)), dist, index, d))
        return min(ranked, key=lambda pair: pair[:3])[-1] if ranked else None

    def _task_turn(self, station, distance):
        # Break close ties on routine walks. Follow our own recent direction
        # when two jobs are about as close, without displacing an urgent job,
        # an interaction already in reach or a model-chosen destination.
        if (self.current or self.alarm or self.urgent or self.v['dead'] or
                self.policy.approach != 'work' or self.objective.task_focus or
                self.flags.intersection(('group', 'bait', 'rush', 'deadline'))):
            return 0.
        x, y = self.v['x'], self.v['y']
        dx = (station['x']-x) / max(3., distance)
        dy = (station['y']-y) / max(3., distance)
        ax, ay = self.task_bias
        cost = ax*dx + ay*dy
        for tick, room in reversed(self.book.rooms):
            if not 0 <= self.now - tick <= 26000:
                break
            field = maps.dynamic(self.v)
            if room == self.book.room:
                continue
            if field:
                prior = next((p for p in field['places'] if maps.label(p) == room), None)
                if not prior:
                    continue
                px, py = prior['x'], prior['y']
            elif room in ROOMS[1:]:
                px, py = PLACES[ROOMS.index(room)]
            else:
                continue
            if px != x or py != y:
                ux, uy = x-px, y-py
                cost += 2.2 * max(0., -(ux*dx+uy*dy) / max(3., hypot(ux,uy)))
                break
        return min(2.1, max(-2.1, cost))

    def duty(self, destinations=None):
        if 'order-no-task' in self.orders or not self.p['tasks'] or (self.hostile and not self.objective.task_focus and
                self.role not in ('Crewpostor', 'Hypocrite', 'Duality', 'Cherokious', 'Accumulator')):
            return
        if self.role == 'Duality' and self.confirmed_kills <= self.s['done'] and self.ready_attack:
            return
        choices = []
        stages = {q['id']: q for q in self.details['tasks']}
        for task in self.v['tasks']:
            k = task['id']
            t = stages.get(k)
            if (t is None or task['done'] or t['submitted'] or t['ready_at'] > self.now or
                    not 0 <= t['stop'] < len(task['stops']) or task['use'] == 2):
                continue
            s = task['stops'][t['stop']]
            if self.s['restricted'] and self.s['restricted'] == s['room']:
                continue
            if (self.role == 'Crewpostor' and s['reachable'] and not self.v['dead'] and
                    t['stage'] + 1 == t['count'] and not viable_neighbour(self)):
                continue
            d = Decision('task' if s['reachable'] else 'to_task', k, t['stage'])
            if not self.allowed(d):
                continue
            distance = maps.travel_distance(self.v, s)
            score = distance + self.station_bias(task, t, s)
            if d.kind == 'task':
                score -= 15
            elif len(stages) > 1:
                score += self._task_turn(s, distance)
            if t['stage']:
                score -= 1.4
            if self.policy.approach in ('rush', 'travel') or self.objective.task_focus or self.urgent:
                score += min(3, t['count']-t['stage']-1) * .95
            if (self.policy.approach in ('bait', 'group', 'guard') or
                    self.flags & {'bait', 'group'}) and s['room'] in BUSY:
                score -= 1.5
            if (self.policy.approach == 'isolate' or 'distance' in self.flags) and s['room'] in QUIET:
                score -= 2.
            if (self.policy.approach == 'collect' and s['room'] in range(len(ROOMS)) and
                    ROOMS[s['room']] != self.book.room):
                score -= 1.
            if 'risk' in self.flags and not self.objective.task_focus:
                score += 3.
            # Resolve equally close stations independently per actor.
            rank = score + ((k + self.v['player']) % 4) / 8
            choices.append((rank, k, d))
            if destinations is not None and d.kind == 'to_task':
                destinations.append((rank, self._panel_option(d, t['stop'], task, s)))
        return min(choices)[2] if choices else None

    def _room_pause(self, room):
        if (self.v.get('field') or {}).get('mode', 'Standard') != 'Standard':
            return self.rng.randint(30, 240)
        # Look around at the end of a walk, never between strides. Once
        # tasks are done, a short stop with other people in sight is more
        # useful than continually changing rooms. Reports and alarms still
        # take priority. This timing is independent of model availability.
        if 'continuous' in self.flags or 'rogue-run' in self.cues:
            return 0
        if self.policy.approach in ('ambush', 'trap'):
            return self.rng.randint(1600, 2800)
        if (self.finished and self.objective.friendly and self.policy.approach == 'work'
                and not self.trip and not self.urgent and not self.danger and not self.alarm
                and not self.v['dead'] and not self.v['bodies'] and room in range(1, 15)):
            company = any(person.get('visible', True) for person in self.v['nearby'])
            if self.rng.random() < (.79 if company else .48):
                return self.rng.randint(1150 if company else 750, 2450 if company else 1650)
        return self.rng.randint(180, 720)

    def _remember_arrival(self, d, tick):
        field = maps.dynamic(self.v)
        if field and field['mode'] == 'Standard' and field.get('provider') in ('Custom', 'LevelImposter'):
            # The next connected floor can reuse Area IDs. Only remember
            # an actual arrival, including its location, for this seat.
            for p in field['places']:
                if p['id'] == d.target:
                    self.floor_visits.append((d.target, p['x'], p['y']))
                    break
        # The final approach can differ from a straight line to the destination.
        # Keep only the last short stride, and only after confirmed arrival.
        self.arrival_heading = None
        if self.walk_sample:
            key, before, x, y, _, idle, _, _, heading = self.walk_sample
            if (key[:4] == (self.life, self.role_key, 'roam', d.target) and
                    heading and idle < 180 and 0 <= tick-before <= 400):
                self.arrival_heading = tick, x, y, heading

    def _carry_heading(self):
        if (self.arrival_heading and not self.current and not self.v['dead'] and
                not self.v['in_vent'] and not self.v['meeting'] and not self.v['bodies'] and
                not self.alarm and not self.danger and not self.urgent and
                self.policy.approach in ('work', 'survive', 'stealth')):
            tick, x, y, heading = self.arrival_heading
            if 0 <= self.now-tick <= 1300 and hypot(self.v['x']-x, self.v['y']-y) <= 1.35:
                return heading

    def roam(self, preferred=None, direction=-1, flee=False, *, destinations=None, preview_from=None):
        style = self.policy.approach
        menu = BUSY if style in ('group', 'escort', 'guard', 'bait', 'trap', 'hunt', 'ambush', 'frame') else (
            QUIET if style in ('stealth', 'survive', 'isolate') else tuple(PLACES))
        if 'distance' in self.flags or flee:
            menu = QUIET
        elif self.flags & {'bait', 'group'} or self.first_possible and 'first_bait' in self.flags:
            menu = BUSY
        if self.role in ('Bargainer', 'AntiAdminer', 'Telecommunication') and self.elapsed > 12000:
            menu = DEVICES + BUSY
        if self.role == 'Chemist':
            menu = tuple(n for n in range(1, min(len(ROOMS), 15)) if ROOMS[n] not in self.rooms_used)
        if self.role == 'Patroller' and self.patrol and preferred is None:
            boosts = ('speed', 'vent') if flee else ('cooldown', 'range', 'vision', 'sabotage')
            menu = tuple(self.patrol[x] for x in boosts if x in self.patrol) or menu
        if not flee and (self.role == 'RoomRusher' or self.role == 'Rogue' and 'rogue-room' in self.cues):
            preferred = self.s['region']
        if self.track and self.track[1] >= self.now:
            direction = self.track[0]
        elif (self.s['direction'] in range(8) and 'no_arrow' not in self.flags and
                (style in ('hunt', 'investigate', 'patrol', 'deliver', 'travel') or
                 'arrow' in self.flags or self.role in ('Rabbit', 'Sensor', 'Spiritualist', 'Adventurer'))):
            direction = self.s['direction']
        x, y = preview_from if preview_from is not None else (self.v['x'], self.v['y'])
        # A soft preference on routine walks only. Every candidate stays
        # available to the model, including the way we just came.
        heading = (self._carry_heading() if preview_from is None and not flee and
                   preferred is None and direction == -1 else None)
        goals = []
        if field := maps.dynamic(self.v):
            avoid = self.v['nearby'] if flee else ()
            # Sparse layouts may have dozens of unlabeled floor samples.
            # Let a routine walk explore beyond the last six stops while
            # preserving every destination, bearing and urgent escape.
            repeat = Counter()
            if (self.floor_visits and not flee and preferred is None and direction == -1 and
                    any(p['name'].startswith('Area') for p in field['places'])):
                for age, place in enumerate(reversed(self.floor_visits), 1):
                    repeat[place] += 8 * (1 - age / 29)
            for score, point in maps.ordered_places(field, (x, y), self.journeys, self.task_bias,
                    preferred=preferred, direction=direction, avoid=avoid, restricted=self.s['restricted'],
                    heading=heading):
                key = point['id']
                if repeat:
                    score += repeat[key, point['x'], point['y']]
                d = Decision('roam', key)
                if not self.allowed(d):
                    continue
                goals.append((score, key, d))
                if destinations is not None and not flee and preferred is None:
                    destinations.append((score, Option('roam', key, 0, 0, key, point['x'], point['y'],
                                                        direction, site=maps.label(point))))
            return min(goals)[2] if goals else None
        for number, (tx, ty) in PLACES.items():
            point = Decision('roam', number)
            if (number == self.s['restricted'] or self.s['restricted'] == 2 and number == 15 or
                    not self.allowed(point)):
                continue
            dist = hypot(tx-x, ty-y)
            if dist < 2. and number != preferred:
                continue
            # A forecast must not consume the personal policy's random stream.
            score = (0 if preview_from is not None else self.rng.random()*6) + .22 * dist - 3.8 * (number in menu)
            if heading:
                projection = ((tx-x)*heading[0] + (ty-y)*heading[1]) / dist
                score += 2.4 * max(0., -projection)
            if self.role == 'Patroller' and number in self.patrol.values() and number in menu:
                score -= 4.
            score += (5 if style != 'ambush' else 2) * self.journeys.count(number)
            if number == preferred:
                score -= 25
            sector = -1
            if direction in range(8) and not flee:
                sector = round(atan2(ty-y, tx-x) * 4 / pi) % 8
                score += 2.75 * min((sector-direction) % 8, (direction-sector) % 8)
            if flee:
                # Allergy does not disclose which player is causing it.
                avoid = self.v['nearby'] if 'allergy' in self.cues or self.role == 'Haunter' else self.enemies
                score -= min((hypot(tx-q['x'], ty-q['y']) for q in avoid), default=0) * .45
                if self.hostile and self.book.last_kill and self.now-self.book.last_kill < 5200:
                    # Leave the scene by a nearby exit. Avoid running back
                    # past the body or straight into a group.
                    score += .68 * abs(dist - 6.) + 8 * (number in range(len(ROOMS)) and
                                                         ROOMS[number] == self.book.room)
                    score += 3 * sum(hypot(q['x']-tx, q['y']-ty) < 3 for q in self.v['nearby'])
                if self.role == 'Haunter':
                    # Value a clear first step more than a distant destination.
                    score -= 4 * min((hypot(x+(tx-x)/dist-q['x'], y+(ty-y)/dist-q['y'])
                                      for q in avoid), default=0)
            goals.append((score, number, point))
            # When the player's own arrow gives a bearing, only offer rooms
            # in that exact sector. A changed bearing retires the prediction.
            if destinations is not None and not flee and preferred is None and direction == sector:
                destinations.append((score, Option('roam', number, 0, 0, number, tx, ty, direction)))
        return min(goals)[2] if goals else None

    def _same_trip(self):
        return self.trip and self.trip.meeting == self.meetings and self.trip.state == (self.key, self.role_key)

    def _end_trip(self, reason):
        if self._same_trip():
            where = (' near ' + self.trip.room) if self.trip.room else ''
            outcome = 'arrived' if reason == 'arrived' else 'travel unconfirmed'
            self.debate.earlier_plan = self.trip.purpose + ' (' + outcome + where + ')'
        self.language.decisions.stats['plans_' + reason] += 1
        self.trip = None
        self.language.routes.cancel(self.slot)

    def _planning(self):
        m = self.debate
        m.next_plan = None
        m.planning = bool(self.language.decisions.enabled and self.language.decisions.channel and
                          not self.v['dead'] and not self.urgent and
                          self.role != 'RoomRusher' and not (self.role == 'Rogue' and 'rogue-room' in self.cues))
        m.current_plan = self.trip.purpose if self.trip else ''

    def _take_plan(self):
        # Only consume a private field returned for this turn. Never parse a
        # public claim, another speaker's request, or a human's chat as a goal.
        m = self.debate
        raw, m.next_plan = m.next_plan, None
        if not m.planning or raw is None:
            return
        plan = clean_plan(raw)
        if self.trip and self.trip.purpose == plan:
            return
        if self.trip:
            self._end_trip('revised')
        if not plan:
            return
        self.trip = MeetingTrip(0 if maps.dynamic(self.v) else place_of(plan), self.meetings, (self.key, self.role_key), plan)
        self.language.decisions.stats['plans_made'] += 1

    def _approach(self):
        run, owner, generation, number, _ = self.key
        return Approach(run, self.slot, owner, generation, number, self.life, self.meetings,
                        self.trip.place, self.trip.purpose, mission(self.p), **self._chart())

    def _chart(self):
        field = maps.dynamic(self.v)
        if field:
            return dict(ship=maps.ship(field), layout=tuple(maps.label(p) for p in field['places']))
        return {}

    def _consider_return(self):
        # The ballot is closed. With no explicit plan, a silent voter or a
        # speaker can use spare time for one destination proposal. No commands
        # or character positions are available until play really resumes.
        desk = self.language.routes
        if self.trip:
            if not self.trip.follows_player:
                if desk.prepare_approach(self._approach(), first=not self.trip.prepared):
                    self.trip.prepared = True
            return
        if not self.language.embedded or not self.debate.planning or self.v['dead']:
            return
        fresh = self.reflection is None
        if fresh:
            run, owner, generation, number, _ = self.key
            memory = self.book.memory
            vote = memory.ballot_memory(self.debate.confirmed_vote)
            own = self.book.walk_remarks()
            suggestion = self.book.meetup_note()
            # A quiet player can have unfinished business too. Only a
            # previously observed assignment can start this on its own.
            # The destination must bind again in the new play view.
            if not (vote or own or suggestion or self.book.in_progress):
                return
            prior = self.book.in_progress or self.book.interrupted_walk
            notes = tuple(x for x in (vote, suggestion, 'Before voting I was ' + prior if prior else '') if x)
            self.reflection = Approach(run, self.slot, owner, generation, number, self.life,
                                       self.meetings, 0, '', mission(self.p), own, notes, **self._chart())
        desk.prepare_approach(self.reflection, first=fresh)

    def _trip_route(self, duties, origin, *, preview=False):
        """Ground a participant's own private intention on return from a vote."""
        trip = self.trip
        if not self._same_trip() or trip.life != self.life or trip.action or self.current:
            return
        if (not self._routine(preview=preview) or self.urgent or self.v['dead'] or
                trip.place and trip.place == self.s['restricted']):
            if not preview:
                self._end_trip('priority')
            return
        # A follow plan depends on sight once the meeting has closed. No
        # advance prediction or second model decision can establish that.
        follow = trip.follows_player
        if preview and follow:
            return
        space = self._space(duties, origin)
        # When a place was explicit the planner may approach it indirectly
        # once. It cannot replace the destination with a different objective.
        front = resolve(Proposal(trip.purpose, trip.room or trip.purpose), space)
        if follow:
            if not front or front.kind != 'follow' or not front.valid():
                self._end_trip('unavailable')
                return
            self.language.routes.cancel(self.slot)
            self.private_goal = trip.purpose
            self.route_receipt = dict(source='plan', options=len(space), after_vote=True, via=False)
            return self._movement(front)
        if trip.place and not front:
            if not preview:
                self._end_trip('already_there' if self.book.room == trip.room else 'unavailable')
            return

        def progress(o):
            if not front:
                return True
            if o == front or (front.kind == 'roam' and front.place == o.place):
                return True
            if trip.approached or front.kind in ('stay','follow') or o.kind != 'roam':
                return False
            direct = hypot(front.x-origin[0], front.y-origin[1])
            step = hypot(o.x-origin[0], o.y-origin[1])
            finish = hypot(o.x-front.x, o.y-front.y)
            return step < direct and 1.5 <= finish < direct and step + finish <= direct + 4.

        result = self._request_trip(space, origin, front, trip=trip, preview=preview, admit=progress)
        if preview:
            return
        trip.forecast = None
        selected, receipt = result
        if selected is None:
            if not front:
                # An unbound intention still belongs to this player and can
                # inform the next prediction. Do not credit a local walk to it.
                self.private_goal = trip.purpose
                self._end_trip('unavailable')
                return
            selected, receipt = front, dict(source='plan', options=len(space))
            self.private_goal = trip.purpose
        via = bool(front and front.place and selected.place != front.place)
        self.route_receipt = dict(receipt, after_vote=True, via=via)
        if selected.kind == 'stay':
            self._end_trip('held')
        return self._movement(selected)

    def _waiting_at_table(self):
        # After a vote the personal view can arrive several seconds before
        # the ejection screen clears. Keep using fresh views during that time.
        return (self.last_meeting == self.opened and self.meetings > 0 and
                self.elapsed < 12000 and self.p['immobile'] and not self.current)

    def _departure_window(self):
        # An ejection can keep the guest seated after play views resume.
        # Start the short departure window at the first unlocked view, once.
        # The original model deadline, life, role and location checks still
        # apply. A later lock cannot reset the clock or restore a lost plan.
        if not self.opening or not 0 <= self.elapsed < 12000:
            return False
        if not isinstance(self.opening.context, Approach):
            return self.elapsed < 1800
        if self.return_ready is None:
            if self._waiting_at_table():
                return True
            self.return_ready = self.now
        return 0 <= self.now - self.return_ready < 1800

    def _trip_allowed(self):
        return (not self.deadline_due and not self.s['hold'] and
                not self.v['bodies'] and not self.v['in_vent'] and
                not (self.v['walk'] or {}).get('evacuate') and 'allergy' not in self.cues and
                not self.orders.intersection(('order-task', 'order-hit')))

    def _routine(self, *, preview=False):
        # An occupied playback queue also sets Immobile. A forecast has no
        # authority to issue an input or relax the final departure checks.
        in_transit = self.current and self.current['kind'] in ('to_task', 'task', 'roam', 'follow', 'to_cams', 'watch_cams')
        return (self._trip_allowed() and not self.alarm and
                (not self.p['immobile'] or preview and (in_transit or self._waiting_at_table())))

    def _camera_option(self):
        """The public console is a destination. No feed until a confirmed stop there."""
        station = self.v.get('camera')
        if (not station or self.v['dead'] or self.v['in_vent'] or self.alarm or self.urgent or
                self.s['restricted'] == 11 or self.s['hold'] or self.now < self.next_camera or
                station['room'] != 11 or station['id'] != 11 or not self.allowed(Decision('to_cams'))):
            return
        return Option('to_cams', -1, 0, 0, 11, station['x'], station['y'], console=11)

    def _space(self, duties, origin):
        """All current legal bindings, independent of the fallback's ranking."""
        options = [o for _, o in duties if o.valid()]
        if not self.v['dead']:
            field = maps.dynamic(self.v)
            if field:
                for point in field['places']:
                    i, x, y = point['id'], point['x'], point['y']
                    if (self.s['restricted'] and point['room'] == self.s['restricted'] or
                            hypot(x-origin[0], y-origin[1]) < point['radius'] + .25 or
                            not self.allowed(Decision('roam', i))):
                        continue
                    options.append(Option('roam', i, 0, 0, i, x, y, site=maps.label(point)))
            for i, (x, y) in (() if field else PLACES.items()):
                if (i != self.s['restricted'] and not (self.s['restricted'] == 2 and i == 15) and
                        hypot(x-origin[0], y-origin[1]) >= 1.5 and self.allowed(Decision('roam', i))):
                    options.append(Option('roam', i, 0, 0, i, x, y))
            cam = self._camera_option()
            if cam:
                options.append(cam)
            for person in self.v['nearby']:
                shade = color(person['color'])
                actor = person['id']
                if (shade and person.get('visible', True) and actor >= 0 and actor != self.v['player'] and
                        self.allowed(Decision('follow', actor))):
                    options.append(Option('follow', actor, 0, 0, 0, person['x'], person['y'], label=shade))
            options.append(Option('stay', -1, 0, 0, 0, *origin))
        return tuple(dict.fromkeys(options))

    def _measure_walk(self):
        """Count within-route stops in the guest view. No position goes into a log."""
        old, self.walk_sample = self.walk_sample, None
        current = self.current or {}
        # Powers.immobile is an INPUT lock. The host also sets it when
        # normal movement is playing back (velocity, queued positions).
        # Measure those views without changing any input or physics gate.
        if (current.get('state') not in ('moving','route') or self.v['dead'] or self.v['meeting']
                or self.s.get('hold') or self.v.get('in_vent')):
            return
        key = (self.life, self.role_key, current.get('kind'), current.get('target'),
               current.get('number'), current.get('until'))
        x, y = self.v['x'], self.v['y']
        underway, idle, no_surface, settled = False, 0, 0, 0
        heading = None
        if old and old[0] == key:
            _, before, px, py, underway, idle, no_surface, settled, heading = old
            gap = self.now-before
            distance = hypot(x-px, y-py)
            if not 0 < gap <= 350 or distance > 1.75:
                # A gap in the samples says nothing about a gap in movement.
                self.metrics['walk_discontinuities'] += int(gap > 350)
                underway, idle, no_surface, settled = False, 0, 0, 0
                heading = None
            elif distance > .015:
                # Count a near reversal between substantial consecutive
                # steps. Camera noise or an ordinary right-angle bend need
                # not look like a U-turn. Retain no vectors in the journal.
                current_heading = ((x-px)/distance, (y-py)/distance) if distance >= .06 else None
                if heading and current_heading and idle < 180:
                    self.metrics['walk_turn_samples'] += 1
                    dot = heading[0]*current_heading[0] + heading[1]*current_heading[1]
                    if dot < -.8660254:
                        self.metrics['walk_reversals'] += 1
                heading = current_heading
                if underway:
                    self.metrics['walk_intervals'] += 1
                    self.metrics['walk_sample_ms'] += gap + idle
                    if idle >= 180:
                        self.metrics['walk_stops'] += 1
                        if idle >= 500:
                            self.metrics['walk_pauses_500ms'] += 1
                        if idle >= 1000:
                            self.metrics['walk_pauses_1000ms'] += 1
                        self.metrics['walk_still_ms'] += idle
                        self.metrics['walk_longest_ms'] = max(self.metrics['walk_longest_ms'], idle)
                        self.metrics['walk_no_surface_ms'] += no_surface
                        self.metrics['walk_settled_ms'] += settled
                        self.metrics['walk_settling_ms'] += idle - no_surface - settled
                underway, idle, no_surface, settled = True, 0, 0, 0
            else:
                idle += gap
                # Distinguish a missing walk surface from time waiting for
                # physics to settle and time with an already settled surface.
                # Do not infer a cause or use these counters to permit movement.
                w = self.v.get('walk')
                if not w:
                    no_surface += gap
                elif w.get('stable', 0) >= 6 and w.get('duration_ms', 0) >= 150 and w.get('queue', 2) <= 1:
                    settled += gap
                # Count long waits while still happening, even if the first
                # step never arrives or a meeting ends this trip. Keep these
                # separate from the interior, resumed-pause statistic above.
                if idle >= 3000:
                    first = idle - gap < 3000
                    self.metrics['walk_stalls'] += int(first)
                    self.metrics['walk_stalled_ms'] += idle if first else gap
                    self.metrics['walk_stalled_no_surface_ms'] += no_surface if first else (0 if w else gap)
                    self.metrics['walk_max_stall_ms'] = max(self.metrics['walk_max_stall_ms'], idle)
        # Count an interior pause only if the same walk actually resumes. Finishing
        # a task, stopping at a body and choosing a new goal are separate.
        self.walk_sample = (key, self.now, x, y, underway, idle, no_surface, settled, heading)

    def _forecast_window(self, distance):
        # Scheduling hint only, from this player's travel and hands. A
        # camera visit or task often leaves time to plan a little earlier.
        speed = (self.v.get('walk') or {}).get('speed', 2.5)
        if type(speed) not in (int, float) or not .1 <= speed <= 20:
            speed = 2.5
        current = self.current or {}
        activity = current.get('kind')
        pause = max(0., (self.wait_until - self.now) / 1000.)
        if activity != 'task':
            self.panel_visit = None
        if activity in ('task','to_task'):
            # Estimate from the visible assignment and elapsed visit. The
            # transport deadline for a minigame can be much later than its
            # completion. It must never be treated as expected play time.
            key = current.get('target'), current.get('number'), current.get('until')
            panel = next((t.get('type') for t in self.v['tasks'] if t['id'] == key[0]), None)
            span = {0:10., 3:7., 4:14., 5:4.8, 6:14., 7:9., 12:7., 15:10.}.get(panel, 5.)
            if activity == 'task':
                if not self.panel_visit or self.panel_visit[0] != key or self.panel_visit[1] > self.now:
                    self.panel_visit = key, self.now
                span -= (self.now - self.panel_visit[1]) / 1000.
            pause = max(pause, span)
        elif activity == 'watch_cams':
            pause = max(pause, min(9., (current.get('until', self.now) - self.now) / 1000.))
        elif activity == 'to_cams':
            pause = max(pause, 5.)
        elif self._waiting_at_table():
            pause = max(pause, 2.)
        return distance / speed + pause

    def _request_trip(self, space, origin, default=None, *, trip=None, preview=False, admit=None, underway=''):
        run, owner, generation, number, player = self.key
        memory = self.book.memory
        lead = place_of(memory.camera_lead(self.now)) if not self.v['dead'] else 0
        # A fresh movement decision can take our last public promise into
        # account, or depart from it. No chat text is ever resolved as a walk.
        claim, vote, suggestion = '', '', ''
        if (self.language.embedded and not trip and not self.private_goal and
                not self.v['dead'] and self.meetings and 0 <= self.now-self.last_meeting < 20000):
            claim = self.book.walk_remarks()
            # A quiet guest can also remember the choice it actually cast.
            # Only the model sees this history. Fresh vision alone can
            # identify a target for the movement resolver.
            vote = memory.ballot_memory(self.debate.confirmed_vote)
            suggestion = self.book.meetup_note()
        field = maps.dynamic(self.v)
        chart = maps.map_points(field) if field else ()
        context = Context(run, self.slot, owner, generation, number, player, self.life, self.role_key,
                          self.s['restricted'], mission(self.p, self.v['dead']),
                          trip.place if trip else 0, lead, trip.purpose if trip else self.private_goal,
                          self.meetings, bool(trip and trip.approached), own_words=claim,
                          ship=maps.ship(field) if field else '', chart=chart)
        if field:
            recent = tuple(i for _, room in self.book.rooms for i, _, name in chart if name == room)[-6:]
        else:
            recent = tuple(ROOMS.index(room) for _, room in self.book.rooms if room in ROOMS)
        observations = memory.travel(self.now) if self.language.worker and not self.v['dead'] else ()
        if suggestion:
            observations = (suggestion, *observations)
        if vote:
            observations = (*observations, vote)
        if self.last_trip_result:
            observations = (*observations, self.last_trip_result)
        desk = self.language.routes
        distance = maps.travel_distance(self.v, dict(x=origin[0], y=origin[1])) if preview else 0.
        inbound = 0
        if preview and underway and desk.embedded and (self.current or {}).get('kind') == 'roam':
            room = self.current['target']
            if field:
                here = [p for p in field['places'] if maps.label(p).casefold() == underway.casefold()]
                bound = (len(here) == 1 and here[0]['id'] == room and
                         origin == (here[0]['x'], here[0]['y']) and maps.label(here[0]) == underway)
            else:
                bound = room in PLACES and origin == PLACES[room] and underway == LABELS[room]
            if bound:
                actions = [i for i, r in self.pending.items() if r.life == self.life and
                           r.decision.kind == 'roam' and r.decision.target == room]
                if len(actions) == 1:
                    inbound = actions[0]
        result = desk.consider(context, space, origin, recent, choose=not preview, default=default,
                               observations=observations, location=self.book.room, underway=underway, admit=admit,
                               approach_distance=distance, inbound=inbound,
                               lead_seconds=self._forecast_window(distance) if preview else None,
                               forecast=trip.forecast if trip else None,
                               opening=self.opening if not trip and self._departure_window() else None)
        if not preview:
            self.opening = None
            proposed = desk.take_intent(context)
            if proposed:
                self.private_goal = trip.purpose if trip else proposed.goal
                self.last_trip_result = ''
            return result

    def _movement(self, selected):
        if selected.kind == 'stay':
            self.wait_until = self.now + self.rng.randint(1650, 3900)
            return
        return Decision(selected.kind, selected.target, selected.number)

    def _destinations(self, choices, origin, default=None, *, underway=''):
        if not self.language.worker:
            return default
        options = self._space(choices, origin)
        local = next((o for o in options if default and (o.kind, o.target, o.number) ==
                      (default.kind, default.target, default.number)), None)
        result = self._request_trip(options, origin, local, preview=default is None, underway=underway)
        if default:
            selected, self.route_receipt = result
            return self._movement(selected) if selected else default

    def _walk_memory(self):
        """Own current purpose, never an arrival or another player's intent."""
        current = self.current or {}
        if current.get('state') not in ('route', 'moving'):
            return ''
        kind, target = current.get('kind'), current.get('target')
        if kind == 'roam' and (field := maps.dynamic(self.v)):
            point = next((p for p in field['places'] if p['id'] == target), None)
            return 'heading toward ' + maps.label(point) if point else ''
        if kind == 'roam' and type(target) is int and 0 < target < len(LABELS):
            return 'heading toward ' + LABELS[target]
        if kind == 'to_cams':
            return 'on my way to the cameras in Security'
        if kind == 'to_button':
            return 'heading for the meeting button'
        if (kind == 'follow' and type(target) is int and target >= 0 and target != self.v['player']):
            visible = [p for p in self.v['nearby'] if p.get('visible', True)]
            matches = [p for p in visible if p['id'] == target]
            if len(matches) == 1:
                shade = color(matches[0]['color'])
                if shade and sum(color(p['color']) == shade for p in visible) == 1:
                    return 'following ' + shade
        return ''

    def _task_visit(self):
        """The active assignment and its next console, from this guest's view only."""
        current = self.current or {}
        if current.get('kind') not in ('task', 'to_task'):
            return
        task = current['target']
        stage = next((x for x in self.details['tasks'] if x['id'] == task and
                      x['stage'] == current.get('number')), None)
        item = next((x for x in self.v['tasks'] if x['id'] == task and not x['done']), None)
        if not stage or not item or not 0 <= stage['stop'] < len(item['stops']):
            return
        stop = item['stops'][stage['stop']]
        label = self._assignment_name(item) or 'task'
        if field := maps.dynamic(self.v):
            point = maps.at_station(field, stop)
            if point:
                label += ' at ' + maps.label(point)
        elif stop['room'] in PLACES:
            label += ' at ' + LABELS[stop['room']]
        return label, (stop['x'], stop['y']), stage['submitted']

    def _look_ahead(self):
        desk = self.language.routes
        if not desk.worker:
            return
        if not self._routine(preview=True):
            desk.cancel(self.slot)
            return
        if self.urgent or self.v['dead']:
            desk.drop_stop(self.slot, 'priority')
            job = desk.jobs.get(self.slot)
            if job and job.waypoint:
                desk.cancel(self.slot)
        if (self.opening and isinstance(self.opening.context, Approach) and
                self._waiting_at_table()):
            # Spend the spare inference slot on a guest still considering
            # their next trip. A forecast is rebound only on departure.
            return
        if self.now < self.next_preview or (not self.current and self.elapsed >= 550 and
                                             self.now >= self.wait_until and not self._waiting_at_table()):
            return
        self.next_preview = self.now + 205
        origin = self.v['x'], self.v['y']
        choices = []
        duty = self.duty(choices)
        if self.trip and not self.trip.action and not self.current:
            self._trip_route(choices, origin, preview=True)
            return
        current = self.current or {}
        underway = ''
        if current.get('kind') in ('task', 'to_task'):
            # Predict the next fork from the console we are already visiting.
            task = current['target']
            # The current stop may already be in reach or pending and so
            # absent from the list of *next* trips. Use the active stage.
            visit = self._task_visit()
            if visit:
                underway, origin, _ = visit
            choices = [(rank, x) for rank, x in choices if x.target != task]
        elif current.get('kind') == 'roam':
            if field := maps.dynamic(self.v):
                point = next((p for p in field['places'] if p['id'] == current['target']), None)
                if point:
                    origin, underway = (point['x'], point['y']), maps.label(point)
            else:
                origin = PLACES.get(current['target'], origin)
            if current['target'] in PLACES:
                underway = LABELS[current['target']]
        elif current.get('kind') in ('to_cams','watch_cams'):
            station = self.v.get('camera')
            if station:
                origin = station['x'], station['y']
                underway = 'Security cameras'
        if not choices and self.v['dead'] and (not duty or duty.target == current.get('target') and
                            current.get('kind') in ('task', 'to_task')):
            if self.v['dead'] and not self.p['ghost'] and self.p['basis'] not in ('GuardianAngel', 'SpiritGuide'):
                desk.cancel(self.slot)
                return
            self.roam(destinations=choices, preview_from=origin)
            choices = [(rank, x) for rank, x in choices if hypot(x.x-origin[0], x.y-origin[1]) >= 2.]
        self._destinations(choices, origin, underway=underway)

    def _choose_walk(self, default, choices, priority):
        # Local safety and new view checks apply to any generated destination.
        if default and default.kind in ('to_task', 'roam', 'follow') and self._waiting_at_table():
            return
        if default and default.kind in ('to_task', 'roam', 'follow') and self._routine():
            default = self._destinations(choices, (self.v['x'], self.v['y']), default)
        return self.pick(default, priority)

    def hunt(self):
        if self.v['dead'] and self.policy.approach != 'guard' and not self.policy.rules:
            return
        style = self.policy.approach
        if self.role == 'Deathknight':
            chosen = next((q for q in self.enemies if q['id'] in self.marked and q['distance'] > .8), None)
            if chosen:
                return Decision('follow', chosen['id'])
        if self.partners and (self.objective.partner or 'partner' in self.flags):
            partner = next((i for i in self.near if i['id'] in self.partners and i['distance'] > 1.15), None)
            if partner:
                return Decision('follow', partner['id'])
        if style in ('escort', 'guard', 'group') and self.near and 'distance' not in self.flags:
            q = min(self.near, key=lambda x: (self.suspicion(x['id']), x['distance']))
            if q['distance'] > 1.4 and self.suspicion(q['id']) < 1.:
                return Decision('follow', q['id'])
        if (style in ('hunt', 'deliver', 'stealth', 'ambush', 'frame') or
                self.hostile or self.role in ('Sheriff', 'Vigilante', 'Deputy', 'Witness')):
            for q in sorted(self.enemies, key=lambda p: (p['id'] not in self.marked,
                                                          p['id'] in self.visited, p['distance'])):
                if self.role == 'Vengeance' and self.revenge is not None and q['id'] not in self.marked:
                    continue
                if self.role in ('Postman', 'VengefulRomantic') and q['id'] not in self.marked:
                    continue
                if self.role in ('BountyHunter', 'HeadHunter'):
                    if q['id'] not in self.marked and (self.elapsed < 46000 or
                                                       any(x['id'] in self.marked for x in self.enemies)):
                        continue
                    if len(self.enemies) > 3 or not self.ready_attack:
                        continue
                if self.role in ('Sheriff', 'Vigilante') and self.suspicion(q['id']) < 2:
                    continue
                if style == 'stealth' and not self.lone and not self.dark and not self.aim:
                    continue
                if q['distance'] > .87 and (self.ready_attack or self.available or self.aim):
                    return Decision('follow', q['id'])

    def pick(self, d, priority):
        if d is None:
            return
        if d.kind in ROUTES:
            return self.navigate(d, priority)
        if not self.allowed(d):
            return
        if d.kind in ('task', 'repair', 'watch_cams') and not self.settle():
            return
        return d

    def play(self):
        if self.v['in_vent']:
            return self.pick(self.leave_vent(), 9)
        if ('order-no-task' in self.orders and self.current and
                self.current['kind'] in ('task', 'to_task')):
            return self.pick(Decision('cancel'), 13)
        if self.s['hold'] or self.dark and 'dark_stop' in self.flags:
            return
        if self.v['activity']['moving'] or self.v['activity']['pending']:
            return
        if not self.v['dead']:
            walk = self.v['walk'] or {}
            evacuate = self.s['restricted'] and walk.get('evacuate')
            allergy = 'Allergic' in self.p['modifiers'] and 'allergy' in self.cues
            if evacuate or allergy:
                if self.current:
                    if self.current['state'] == 'interacting':
                        return self.pick(Decision('cancel'), 13)
                    if self.priority >= 13:
                        return
                exit_to = EXITS.get(self.s['restricted']) if evacuate else None
                return self.pick(self.roam(exit_to, flee=True), 13)
            if 'freeze' in self.flags and walk.get('speed', 1) < .1:
                return
        if self.v['alarms'] and (oxygen := self.mask_alarm()):
            # The countdown keeps running while a blocked route cools down.
            # A task started here can occupy the entire remaining window.
            # Wait for a permitted route or a fresh station measurement.
            if self.current and self.current['state'] == 'interacting':
                if self.current['kind'] == 'task':
                    return self.pick(Decision('cancel'), 13)
                return
            mask = self.personal_mask(oxygen)
            if not mask and self.current and self.current['kind'] not in ('to_alarm', 'repair'):
                return self.pick(Decision('cancel'), 13)
            return self.pick(mask, 12)
        if self.current and self.current['state'] == 'interacting':
            if self.current['kind'] == 'task' and (self.v['bodies'] and not self.hostile and self.p['report'] or
                    self.alarm & {3, 8, 21, 58} and self.objective.friendly) and not self.deadline_due:
                return self.pick(Decision('cancel'), 12)
            return
        if self.details['awaiting'] and set(self.details['awaiting']) & {'vent', 'exit_vent', 'vent_move',
                                                                         'emergency', 'report'}:
            return
        if self.role == 'Haunter' and self.v['dead'] and self.p['tasks'] and self.v['tasks']:
            # On the final assignment an opponent can stop us by touching us.
            # Don't learn who was warned. Dodge once, then resume the job.
            if self.haunter_dodge and self.current and self.current['kind'] == 'roam' and self.priority == 11:
                if self.now - self.haunter_dodge >= 1550:
                    return self.pick(Decision('cancel'), 12)
                return
            if (self.s['total'] - self.s['done'] == 1 and
                    (not self.haunter_dodge or self.now - self.haunter_dodge > 8500) and
                    any(q['distance'] < 2.1 for q in self.v['nearby'])):
                d = self.pick(self.roam(flee=True), 11)
                if d:
                    self.haunter_dodge = self.now
                    return d
        if self.role == 'Coroner' and self.trail_until > self.now and self.s['direction'] in range(8):
            if not self.current and self.now >= self.wait_until:
                return self.pick(self.roam(direction=self.s['direction']), 7)
            return
        if (self.role == 'Observer' and self.observing >= 0 and self.now-self.observing_since < 3600 and
                not self.alarm and not self.v['bodies'] and
                any(q['id'] == self.observing and q['distance'] > 1.1 for q in self.near)):
            return self.pick(Decision('follow', self.observing), 6)
        if self.deadline_due and not self.alarm & {3, 8, 21, 58}:
            urgent = self.duty()
            if urgent:
                return self.pick(urgent, 11)
        if ('order-hit' in self.orders and not self.order_hit_sent and self.ready_attack and
                self.p['kill'] and self.hostile and self.role not in ('Mycologist', 'Vengeance') and
                not self.current and not self.lone):
            pursue = self.hunt()
            if self.allowed(pursue):
                return self.pick(pursue, 7)
        if (not self.v['dead'] and self.hostile and self.role in
                ('BountyHunter', 'HeadHunter', 'Impostor', 'ImpostorEHR', 'Vampire') and
                self.book.last_kill > self.opened and 0 <= self.now-self.book.last_kill < 4500 and
                self.breakaway != self.book.last_kill and not self.s['blocked']):
            exit_move = self.vent('escape') if not self.v['nearby'] else None
            if not exit_move:
                exit_move = self.roam(flee=True)
            choice = self.pick(exit_move, 9)
            if choice:
                self.breakaway = self.book.last_kill
                return choice
        if self.can_report and (self.v['bodies'] and self.role not in ('Altruist', 'Occultist', 'Cleaner',
                                'Medusa', 'Vulture') and (not self.hostile or 'loot' in self.flags)):
            body = self.find_body()
            if body:
                return self.pick(body, 11)
        if self.elapsed < 550 or self._watching_keypad():
            return
        if self.alarm & {3, 8, 21, 58} and self.objective.friendly and self.role not in ('Operative', 'SecurityGuard',
                'Mechanic') and not (self.role == 'Adventurer' and self.item == 'wrench'):
            repair = self.repair()
            if repair:
                return self.pick(repair, 10)
            if self.now < self.recheck_alarm_until and not self.v['dead']:
                return
        support = self.intervene()
        if support:
            return self.pick(support, 6)
        if self.policy.approach == 'deliver' and not self.marked and self.s['direction'] >= 0 and not self.current:
            return self.pick(self.roam(), 3)
        d = self.power()
        if d:
            p = 6 if d.kind == 'follow' else 7
            if d.kind == 'to_vent' and self.role in ('Oxyman', 'Addict', 'Vector', 'Revolutionist', 'Tank'):
                p = 9
            result = self.pick(d, p)
            if result:
                return result
            self.intent = None
            self.subject = -1
        hold, onward = self.sequence_goal()
        if hold:
            return self.pick(onward, 9)
        if self.channelled and self.last_target >= 0 and self.now - self.last_action < 5600:
            if any(q['id'] == self.last_target for q in self.near):
                return
        if self.can_report and self.v['bodies'] and self.role not in ('Cleaner', 'Altruist', 'Occultist', 'Medusa', 'Vulture'):
            if not self.hostile or self.recent and not self.book.last_kill and self.policy.approach == 'frame':
                body = self.find_body()
                if body:
                    return self.pick(body, 11)
        if self.alarm and self.role != 'RoomRusher':
            if ('group' in self.flags and self.dark and not self.v['dead'] and not self.hostile and
                    self.elapsed % 12000 < 4200):
                # Glow can wake an adjacent sleeper. Do not ask who is asleep.
                neighbor = next((q for q in self.near if 1.15 < q['distance'] <= 2.4 and
                                 self.suspicion(q['id']) < 1.0), None)
                if neighbor:
                    return self.pick(Decision('follow', neighbor['id']), 8)
            d = self.repair()
            if d:
                return self.pick(d, 8)
        d = self.divert()
        if d:
            return self.pick(d, 6)
        if self.role == 'RoomRusher' and self.s['region'] and not self.current:
            return self.pick(self.roam(self.s['region']), 7)
        if (self.first_possible and 'first_bait' in self.flags and self.enemies and
                not self.v['dead'] and 2500 < self.elapsed < 20000 and not self.alarm):
            lure = max(self.enemies, key=lambda q: self.suspicion(q['id']) - q['distance'] * .1)
            if lure['distance'] > 1.0:
                return self.pick(Decision('follow', lure['id']), 5)
        if self.role in ('Terrorist', 'Specter', 'Sunnyboy') and not self.v['dead'] and (
                self.finished or self.role == 'Sunnyboy' and self.vitals and len(self.vitals) >= 3):
            if self.enemies:
                return self.pick(Decision('follow', self.enemies[0]['id']), 6)
            if self.role == 'Terrorist' and self.finished:
                return self.pick(self.call(), 5)
        if not self.v['dead'] and (self.under_pressure and self.policy.approach not in (
                'bait', 'guard', 'hunt', 'trap') and not self.hostile or
                'distance' in self.flags and any(q['distance'] < 1.2 for q in self.near)):
            if self.policy.approach == 'survive' or 'distance' in self.flags:
                if self.current and self.current['kind'] == 'roam':
                    return
                return self.pick(self.roam(flee=True), 6)
        if self.objective.friendly and not self.v['dead'] and (self.finished or 'emergency' in self.flags):
            if not self.alarm and self.danger and self.elapsed > 25000:
                d = self.call()
                if d:
                    return self.pick(d, 6)
        if self.current or self.now < self.wait_until:
            return
        if not self.urgent and self._routine() and self.language.routes.awaiting_task(self.slot):
            return
        if self.monitor_until:
            if (self.now > self.monitor_until or not self._routine() or self.v['dead'] or self.urgent or
                    not (self.v.get('camera') or {}).get('reachable')):
                self.monitor_until = 0
            else:
                return self.pick(Decision('watch_cams', number=self.rng.randint(4, 9)), 5)
        if self.role == 'Leery' and self.observing >= 0 and self.observing not in self.visited and (
                'investigating' in self.cues and self.now - self.observing_since < 12000):
            return
        destinations = []
        duty = self.duty(destinations)
        if self.trip and not self.trip.action and not self.alarm and not self._waiting_at_table():
            if self._routine() and not self.urgent and (not duty or duty.kind != 'task'):
                route = self._trip_route(destinations, (self.v['x'], self.v['y']))
                if route or self.now < self.wait_until:
                    return self.pick(route, 5)
            else:
                self._end_trip('priority')
        focus = self.objective.task_focus or self.v['dead'] or 'deadline' in self.flags or self.elapsed < 6500
        if duty and (focus or duty.kind == 'task'):
            return self._choose_walk(duty, destinations, 5)
        follow = self.hunt()
        if self.allowed(follow) and (not duty or self.policy.approach in ('escort', 'guard', 'group') and
                                     self.elapsed % 25000 <= 5200):
            return self._choose_walk(follow, destinations, 3)
        if duty:
            return self._choose_walk(duty, destinations, 4)
        if self.v['dead'] and not self.p['ghost'] and self.p['basis'] not in ('GuardianAngel', 'SpiritGuide'):
            return
        destinations = []
        return self._choose_walk(self.roam(destinations=destinations), destinations, 1)

    def idle(self, frame):
        """Retire an outstanding request even if its cancellation arrived while paused."""
        self.opening = self.reflection = None
        if frame['slot'] != self.slot:
            raise ValueError('Wrong player slot')
        self.language.cancel(self.slot)
        if self.trip and (not frame['owned'] or frame['paused'] or frame.get('fault') or
                          frame.get('lost_host') or
                          (frame['run_id'], frame['owner'], frame['generation'], frame['round']) != self.key[:4]):
            self._end_trip('interrupted')
        if self.key and (frame['run_id'], frame['owner'], frame['generation'], frame['round']) == self.key[:4]:
            self._consume(frame['events'])
        self.walk_sample = self.arrival_heading = None
        if frame['phase'] in ('lobby', 'ended', 'closed') or frame['closed']:
            self.retire()

    def step(self, frame):
        self.route_receipt = None
        if frame['slot'] != self.slot:
            raise ValueError('Wrong player slot')
        v = frame.get('view')
        if (frame.get('status') == 'transition' and frame['phase'] == 'meeting' and not v and
                frame['owned'] and not frame['paused'] and not frame['closed'] and
                not frame.get('fault') and not frame.get('lost_host') and self.key and not self.paused and
                self.in_meeting and (not self.trip or self._same_trip() and self.trip.life is None) and
                (frame['run_id'], frame['owner'], frame['generation'], frame['round']) == self.key[:4]):
            # The ejection screen deliberately withholds play observations
            # and inputs. Only memories from the preceding meeting are used.
            self.language.decisions.cancel(self.slot)
            self._consume(frame['events'])
            self._consider_return()
            return
        if (not v or not frame['owned'] or not frame['permission'] or frame['paused'] or
                frame['phase'] == 'meeting' and not v['meeting'] or frame.get('status') == 'transition'):
            if not v and not self.key and self.language.routes.prepare_opening(frame):
                return
            self.idle(frame)
            return
        key = (frame['run_id'], frame['owner'], frame['generation'], frame['round'], v['player'])
        idea = None
        if key != self.key:
            idea = self.language.routes.take_opening(frame)
            if maps.dynamic(v):
                idea = None
            self._fresh(frame, key)
        self._consume(frame['events'])
        if v['revision'] < self.revision or v['revision'] == self.revision and not frame['speech']:
            return
        self.revision = v['revision']
        self.now = v['tick']
        self.v, self.p = v, v['powers']
        self.details = v['activity']['details']
        self.current = v['activity']['current']
        self.intent = None
        self.subject = -1
        if self.paused:
            self.paused = False
            self.wait_until = self.now + 220
        if not self.p or not self.details or not self.details.get('signals'):
            self.warning = 'missing-personal-view'
            self.language.cancel(self.slot)
            return
        self.s = self.details['signals']
        if self.current and self.current['kind'] in ROUTES and self.current['state'] == 'interacting':
            self.last_position = None
            return
        if (v.get('field') or {}).get('mode', 'Standard') != 'Standard':
            return self.pilot.step(self, frame)
        obj = compose(self.p, v['dead'])
        self.warning = obj.risk if obj else 'unknown-role'
        if self.warning:
            self.language.cancel(self.slot)
            return
        self.objective, self.policy = obj, obj.profile
        self.flags, self.hostile, self.role = obj.flags, obj.hostile, obj.profile.name
        state = (self.role, obj.allegiance, self.flags, self.p['basis'], v['dead'])
        if self.role_key != state:
            if self.role_key:
                prior_love = {}
                if self.role_key[0] == 'Romantic' and self.role == 'VengefulRomantic' and not v['dead']:
                    # Carry forward strictly the most recent witnessed contact
                    # beside our partner, never a new team's private knowledge.
                    for partner in self.partners:
                        last = self.book.seen.get(partner)
                        if not last or self.now - last.tick > 2800:
                            continue
                        close = [o.player for o in self.book.recent(self.now) if o.player != partner and
                                 abs(o.tick-last.tick) < 1300 and hypot(o.x-last.x, o.y-last.y) < 1.8]
                        if len(close) == 1:
                            prior_love[close[0]] = 2.25
                if self.role_key[1] != obj.allegiance or self.role_key[-1] != v['dead']:
                    # Knowledge obtained while dead or on the old team must not leak back.
                    if not v['dead'] or self.role_key[-1] or self.role_key[1] != obj.allegiance:
                        self.remembered_allies.clear()
                    self.book = Notebook(key)
                    self.debate = DebateMind(self.book, self.language, self.rng)
                self._role_reset()
                self.avenging.update(prior_love)
                self.metrics['role_changes'] += 1
            self.role_key = state
        if not self.current:
            self.priority = 0
        if v['life'] != self.life:
            if (self.in_meeting and not v['meeting'] and not v['dead'] and frame['phase'] == 'playing'
                    and self._same_trip() and self.trip.life is None and self.trip.prepared):
                self.trip.forecast = self.language.routes.take_approach(self._approach())
            elif (self.reflection and self.in_meeting and not v['meeting'] and not v['dead']
                  and frame['phase'] == 'playing' and self.reflection.life == self.life and
                  self.reflection.meeting == self.meetings and not self.trip):
                idea = self.language.routes.take_approach(self.reflection)
            self._phase()
            if idea and not v['dead'] and not v['meeting']:
                self.opening = idea
        if not v['in_vent']:
            self.vent_position = None
        self.channelled = self.role in ('Revolutionist', 'Arsonist', 'Scavenger', 'Samurai', 'Analyst', 'Investigator')
        self.can_report = self.p['report'] and 'no_report' not in self.flags and not v['dead']
        counts = self.book.memory.readings.copy()
        self._measure_walk()
        self.book.observe(v)
        # Freeze the active errand in the final living view before a
        # meeting. A destination is neither evidence of arrival nor proof
        # of completion. Only a matching task receipt can update last_work.
        if not v['meeting'] and not v['dead']:
            visit = self._task_visit()
            self.book.interrupted_walk = self._walk_memory()
            self.book.in_progress = (('heading to ' if self.current['kind'] == 'to_task' else 'working on ') +
                                     visit[0] if visit and not visit[2] else '')
        for kind, count in self.book.memory.readings.items():
            if count > counts[kind]:
                self.language.decisions.stats[kind + '_readings'] += count-counts[kind]
        self.observe_role()
        if self._keypad_watch and self._keypad_watch[0] not in self.alarm:
            self._keypad_watch = None
        self.outage_since = {system: self.outage_since.get(system, self.now)
                             for system in self.alarm if system in (7, 14)}
        self.observe_effects()
        incoming = self.cues & {'order-hit', 'order-task', 'order-no-hit', 'order-no-task'}
        if not v['meeting'] and not v['dead']:
            fresh = incoming - self.orders_seen
            self.orders.update(fresh)
            if 'order-task' in fresh:
                self.order_baseline = self.s['done']
            if 'order-hit' in fresh:
                self.order_hit_sent = False
        self.orders_seen = incoming
        if 'order-no-hit' in self.orders:
            self.ready_attack = False
        self.deadline_due = ('deadline' in self.flags and 'deadline-now' in self.cues and
                             not v['dead'] and not self.finished)
        if ('order-task' in self.orders and 'order-no-task' not in self.orders and
                self.s['done'] == self.order_baseline and self.p['tasks'] and not self.finished):
            self.deadline_due = True
        if 'order-hit' in self.orders and 'order-no-hit' not in self.orders and not self.order_hit_sent:
            self.can_report = False
        if self.deadline_due:
            self.can_report = False
        if (v['bodies'] or self.vitals or self.confirmed_kills or
                v['meeting'] and any(row['dead'] for row in v['meeting']['players'])):
            self.first_possible = False
        if v['meeting']:
            self.language.routes.cancel(self.slot)
            self.playing = False
            self.council.update(self)
            special = self.council.special(self)
            if special and not self.allowed(special):
                special = None
            if v['dead']:
                self.language.cancel(self.slot)
                return special
            silent = 'silence' in self.cues
            self._planning()
            answer = self.debate.turn(frame, deceptive=obj.deceptive, role_vote=self.council.vote(self),
                                      silent=silent, special=special, notes=self.council.observations(self),
                                      strategy='survival' if self.role == 'Terrorist' and not self.finished
                                      else self.policy.meeting)
            self._take_plan()
            if self.allowed(answer):
                return answer
            return
        self.playing = self.played = True
        if self.last_position and hypot(self.last_position[0]-v['x'], self.last_position[1]-v['y']) > 1.75:
            self.opening = None
            self.language.routes.cancel(self.slot)
            self.arrival_heading = None
            self.metrics['relocated'] += 1
            self.focus = self.track = self.aim = None
            self.last_position = None
            if self.current:
                return Decision('cancel')
        self.last_position = v['x'], v['y']
        if frame['phase'] != 'playing':
            self.opening = None
            self.language.routes.cancel(self.slot)
            return
        if self.trip and not self.trip.action:
            if (not self._same_trip() or self.trip.life != self.life or
                    self.trip.place and self.trip.place == self.s['restricted'] or self.v['dead'] or
                    not 0 <= self.now-self.last_meeting <= 35000):
                self._end_trip('stale')
            elif (self._trip_allowed() and not self.urgent and
                  (self.alarm or self.trip.deferred and self.current and self.current['kind'] in ('to_alarm', 'repair'))):
                # The meeting may end with a sabotage still active. A repair
                # takes precedence. Remember the purpose for the original
                # time window, never a forecast or pre-alarm input grant.
                if not self.trip.deferred:
                    self.trip.deferred = True
                    self.trip.forecast = None
                    self.language.routes.cancel(self.slot)
                    self.language.decisions.stats['plans_deferred'] += 1
            elif not self._routine(preview=True) or self.urgent:
                self._end_trip('priority')
        if not self._departure_window() or not self._routine(preview=True):
            self.opening = None
        self._look_ahead()
        return self.play()
