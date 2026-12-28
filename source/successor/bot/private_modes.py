"""Per-life decisions for EHR side games, using only the participant's own controls and HUD."""
from __future__ import annotations

from math import hypot

import private_maps as maps
from private_destinations import Context, Option
from private_social import Decision


def distance(view, point):
    return hypot(view['x'] - point['x'], view['y'] - point['y'])


def quiz_wait(view, seconds, rooms):
    """Use the displayed countdown, leaving time to get to a distant answer."""
    if seconds < 0:
        return 5350
    speed = max(1., (view.get('walk') or {}).get('speed', 2.5))
    far = max((maps.travel_distance(view, p) for p in rooms), default=0.)
    # Room entrances can shorten a trip, doors and detours can lengthen it.
    # Preserve at least two seconds to start moving, even for short questions.
    reserve = max(2., min(seconds * .58, 1.85 + 1.3 * far / speed))
    return max(0, min(11500, int(1000 * (seconds - reserve))))


class ModePilot:
    def __init__(self):
        self.assignment = None
        self.chosen = None
        self.consider_until = 0
        self.next_skill = 0
        self.next_contact = 0
        self.next_change = 0
        self.turn = None
        self.last_pick = None
        self.bid_count = 0
        self.pick = self.previous = None
        self.presses = 0
        self.case = None
        self.cast_at = 0
        self.duct_exit = None
        self.tried_duct = None
        self.duct_deadline = 0
        self.duct_started = False
        self.checked_sites = {}
        self.searched = {}
        self.search_attempts = {}
        self.misses = []
        self.patrol_after = 0
        self.read_by = 0
        self.guard_bed_until = 0
        self.warmer = None
        self.crowded = None
        self.depart_at = 0
        self.wait_for_neighbour = False
        self.received_at = None
        self.move_at = 0
        self.snow_capacity = self.snow_speed = self.snow_pet_at = 0
        self.shop_at = self.leave_shop_at = self.snow_space_until = 0
        self.shop_goal = 0
        self.shop_cost = {2: 1, 3: 2}

    def step(self, a, frame):
        v, powers = a.v, a.p
        field = v['field']
        mode = field['mode']
        state = mode, powers['role'], powers['basis'], v['dead']
        if a.life != v['life'] or a.role_key != state:
            self.__init__()
            a.role_key = state
            a.role = powers['role']
            a._phase()
            a.priority = 0
            a.last_position = None
            a.journeys.clear()
            self.move_at = a.now + a.rng.randint(150, 750)
            # EHR 8.1.2's intro blocks the Phantom button for 3 seconds
            # in special modes (8 on Airship). Start from our first live
            # view. Walking and observing are independent of this delay.
            if mode != 'Standard' and powers['basis'] == 'Phantom':
                self.next_skill = a.now + (8200 if field['map'] == 4 else 3200)
        if not a.current:
            a.priority = 0
        a.warning = ''
        a.book.room = maps.current_room(v) or v['area']
        a.playing = frame['phase'] == 'playing' and not v['meeting']
        a.played |= a.playing
        if a.playing and mode == 'TheMindGame':
            # Round four can have several elections without a change of life,
            # class or match. The host deals this seat a new case each time.
            self.case, self.cast_at = None, 0
        if mode == 'TheMindGame' and frame['phase'] == 'meeting' and v['meeting']:
            if not a.paused and not v['dead'] and a.now >= a.wait_until:
                return self.briefcase(a, v['meeting'])
            return
        if not a.playing or a.now < self.move_at or a.paused or a.now < a.wait_until:
            return
        if mode == 'Deathrace' and v['in_vent'] and not v['dead']:
            return self.ride_duct(a, field.get('cue') or {})
        if mode == 'Deathrace' and self.duct_started:
            self.duct_exit, self.duct_started = None, False
            self.duct_deadline = 0
            a.vent_position = None
        if a.last_position and hypot(a.last_position[0]-v['x'], a.last_position[1]-v['y']) > 1.75:
            a.language.routes.cancel(a.slot)
            a.last_position = None
            a.metrics['relocated'] += 1
            if a.current:
                return a.pick(Decision('cancel'), 15)
        a.last_position = v['x'], v['y']
        if powers['immobile'] or not v['walk'] or v['in_vent'] or a.s['hold']:
            return
        if a.current and a.current['state'] == 'interacting':
            return
        cue = field.get('cue') or {}
        seen = [p for p in v['nearby'] if p['id'] >= 0 and not p['ally'] and p['targetable']]
        seen.sort(key=lambda p: p['distance'])
        # A lost acknowledgement fences the exact action for this life.
        # Find another opponent instead of sticking to an unusable target.
        fenced = {r['target'] for r in a.details['uncertain'] if r['kind'] in ('kill', 'double')}
        target = next((p for p in seen if p['id'] not in fenced), None)
        if v['dead']:
            if mode in ('HideAndSeek', 'Speedrun', 'StopAndGo') and powers['tasks']:
                return self.work(a)
            return
        if 'escape' in cue and mode not in ('StopAndGo', 'TheMindGame', 'Quiz'):
            # Only a visible EHR countdown can interrupt our journey. Keep
            # the actual objective to resume after leaving the warning.
            if a.now >= self.next_change or not a.current:
                safe = {g['place'] for g in cue['goals']} if mode == 'NaturalDisasters' else set()
                if a.current:
                    a.priority = 0
                return self.travel(a, flee=True, compass=cue['escape'], only=safe or None)
            return
        if mode == 'StopAndGo':
            # The host also masks individual red and yellow axes on every sample.
            # A temporary signal should not erase a valid objective. The
            # motion driver enforces each axis while the route is suspended.
            if a.current or cue.get('stop_axes', 15) == 15:
                return
            return self.work(a) if a.p['tasks'] and a.v['tasks'] and any(
                not t['done'] for t in a.v['tasks']) else self.travel(a)
        if mode == 'Speedrun':
            if powers['tasks'] and any(not t['done'] for t in v['tasks']):
                return self.work(a, racing=True)
            # In EHR's default format finishing the last task unlocks a
            # kill button. Never assume it until it actually becomes usable.
            return self.chase(a, target) if powers['kill'] and target else self.travel(a, search=True)
        if mode == 'HideAndSeek':
            if powers['kill'] or powers['role'] in ('Seeker', 'EvilSeeker'):
                return self.chase(a, target) if target else self.travel(a, search=True)
            danger = cue.get('selection', -1)
            bearing = None
            if self.warmer:
                level, x, y = self.warmer
                if danger > level and hypot(x-v['x'], y-v['y']) >= .45:
                    # I got warmer along this path. Try the other direction.
                    bearing = x-v['x'], y-v['y']
            if not self.warmer or danger != self.warmer[0]:
                self.warmer = danger, v['x'], v['y']
            if danger >= 4 or (danger < 0 and target and target['distance'] < 2.1):
                return self.travel(a, avoid=seen, flee=True, bearing=bearing)
            if powers['tasks'] and any(not t['done'] for t in v['tasks']):
                if action := self.work(a, racing=True):
                    return action
                # Let an incomplete interaction or journey keep its place.
                if a.current or not a.settle() or 'task' in a.details['awaiting']:
                    return
            return self.travel(a)
        if mode == 'HotPotato':
            if cue.get('carrier') or powers['kill']:
                if self.received_at is None:
                    self.received_at = a.now
                # The cyan name is normally ineligible. Seek a different
                # runner first, but keep a return pass possible in a duel
                # without inspecting a hidden count of living players.
                previous = cue.get('target', -1)
                if target and target['id'] == previous:
                    other = next((p for p in seen if p['id'] != previous and p['id'] not in fenced), None)
                    if other or a.now - self.received_at < 1750:
                        target = other
                if target:
                    return self.chase(a, target, hit=powers['kill'])
                bearing = cue.get('selection', -1)
                return self.travel(a, compass=bearing if bearing in range(8) else -1, search=True)
            self.received_at = None
            return self.travel(a, avoid=seen)
        if mode == 'DoomTag':
            marked = next((p for p in seen if p['id'] == cue.get('target')), None)
            if marked and marked['id'] not in fenced:
                return self.chase(a, marked)
            compass = cue.get('selection', -1)
            if compass in range(8):
                return self.travel(a, compass=compass)
            return self.travel(a, avoid=seen, search=not seen)
        if mode == 'BedWars':
            return self.beds(a, field, cue, target)
        arena = mode == 'Quiz' and cue.get('selection') == 1 and not cue.get('question')
        if mode in ('FFA', 'SoloPVP') or arena:
            if arena and self.assignment is not None:
                self.assignment = self.chosen = None
                a.language.routes.cancel(a.slot)
                a.priority = 0
                if a.current:
                    return self.hold(a)
            if arena and not target and cue.get('goals'):
                # A displayed room is a search area. Only an actual
                # encounter supplies a target, even during a tie-break.
                if action := self.travel(a, only={g['place'] for g in cue['goals']}):
                    return action
            if target and powers['cooldown'] > 2 and target['distance'] < 2.2:
                return self.travel(a, avoid=seen)
            return self.chase(a, target) if target else self.travel(a, search=True)
        if mode == 'Snowdown':
            return self.snow(a, cue.get('snow'), seen)
        if mode == 'TheMindGame':
            return self.mind(a, cue)
        if mode == 'NaturalDisasters':
            if cue.get('goals'):
                # During lightning, shelter in a named building. Between
                # storms prefer remaining buildings to collapsed rooms.
                if cue.get('selection') == 1:
                    return self.objective(a, field, cue)
                safe = {g['place'] for g in cue['goals']}
                if a.current and a.current['kind'] == 'roam' and a.current['target'] not in safe:
                    return self.hold(a)
                self.assignment = self.chosen = None
                return self.travel(a, avoid=seen, only=safe)
            return self.travel(a, avoid=seen)
        if mode == 'CaptureTheFlag' and not cue.get('carrier') and cue.get('goals'):
            # The guest's Phantom button is Pick Up. Get close to the
            # indicated flag first, then wait for our own carrier icon.
            goal = cue['goals'][0]['place']
            flag = next((q for q in field['places'] if q['id'] == goal), None)
            if flag and distance(v, flag) <= flag['radius']:
                if a.current:
                    return self.hold(a)
                if a.settle() and a.now >= a.details.get('ability_at', 0):
                    if action := self.skill(a):
                        return action
        if mode == 'Deathrace':
            # The tutorial ends with a teleport. Movement before a visible
            # next gate would carry an unrelated route onto the race track.
            if not cue.get('goals'):
                self.assignment = self.chosen = None
                return self.hold(a)
            # The Taser needs a targeted strike. The four area/self items
            # use Phantom. An Energy Drink works away from rivals.
            item = cue.get('selection', -1)
            if item == 2 and target and (action := self.strike(a, target)):
                return action
            if (item in (1, 3, 4, 5) and (item == 3 or target and target['distance'] < 2.4)
                    and a.now >= a.details.get('ability_at', 0)):
                if action := self.skill(a):
                    return action
            if cue.get('shortcut') and cue.get('goals') and a.p['vent'] and not a.s['blocked']:
                if action := self.shortcut(a, field, cue):
                    return action
                if self.duct_exit is not None and a.now < self.duct_deadline:
                    return
            else:
                self.tried_duct = None
        if mode in ('CaptureTheFlag', 'KingOfTheZones'):
            if target and not cue.get('carrier'):
                if action := self.strike(a, target):
                    return action
            if mode == 'KingOfTheZones' and target and powers['cooldown'] <= 1.25:
                # Press a visible rival in the objective. Avoid chasing
                # someone out into a corridor or camping the doorway.
                for goal in cue.get('goals', ()):
                    zone = next((p for p in field['places'] if p['id'] == goal['place']), None)
                    if (zone and zone['name'] == v['area'] and
                            distance(target, zone) <= max(2.4, zone['radius'] * 2)):
                        # The runtime acknowledges follow immediately within
                        # .65 units. Guard this spot until we can strike again.
                        if target['distance'] <= .65:
                            return self.hold(a)
                        if action := self.chase(a, target, hit=False):
                            return action
        if mode in ('RoomRush', 'KingOfTheZones', 'Deathrace', 'CaptureTheFlag', 'Mingle', 'Quiz'):
            if cue.get('goals'):
                return self.objective(a, field, cue)
            if self.assignment is not None:
                self.assignment = self.chosen = None
                a.language.routes.cancel(a.slot)
                if a.current:
                    return self.hold(a)
            if mode == 'Quiz':
                # Stop searching the arena as soon as our HUD changes.
                return self.hold(a)
            if mode == 'Mingle' and a.s['direction'] not in range(8):
                return
            return self.travel(a)
        return None

    @staticmethod
    def hold(a):
        if a.current and a.current['kind'] in ('follow', 'roam', 'to_task'):
            return a.pick(Decision('cancel'), 15)

    def shortcut(self, a, field, cue):
        # The MIRA race prompt allows a specific pair. Only enter if the
        # local map shows that both ends exist and are directly connected.
        goal = next((p for p in field['places'] if p['id'] == cue['goals'][0]['place']), None)
        pair = [q for q in a.v['vents'] if q['id'] in cue['shortcut']]
        if goal is None or len(pair) != 2 or self.tried_duct == goal['id']:
            return
        end, start = sorted(pair, key=lambda q: distance(q, goal))
        if (end['id'] not in start['links'] or distance(a.v, start) > 6 or
                distance(a.v, goal) < distance(end, goal) + 2 or
                a.now < a.details.get('vent_at', 0)):
            return
        if start['reachable'] and start['allowed']:
            if a.current:
                return self.hold(a)
            if action := a.pick(Decision('vent', start['id']), 11):
                self.tried_duct = goal['id']
                self.duct_exit = end['id']
                self.duct_deadline = a.now + 4600
                return action
        elif not start['reachable']:
            return a.pick(Decision('to_vent', start['id']), 11)

    def ride_duct(self, a, cue):
        # Wait out the entry animation. Exit at the first opportunity if
        # the shortcut was withdrawn, changed or not linked. No random hop.
        here = a.v['inside']
        if here < 0:
            return
        if here != a.vent_position:
            a.vent_position = here
            a.vent_ready = a.now + (450 if self.duct_started else 1250)
            self.duct_started = True
        if (a.now < a.vent_ready or a.v['activity']['pending'] or
                set(a.details['awaiting']) & {'vent', 'vent_move', 'exit_vent'}):
            return
        vents = {v['id']: v for v in a.v['vents']}
        end = self.duct_exit
        if (end is not None and end != here and a.now < self.duct_deadline and not a.s['blocked']
                and end in cue.get('shortcut', ()) and here in cue['shortcut'] and
                end in vents and vents[end]['allowed'] and here in vents and end in vents[here]['links']):
            if action := a.pick(Decision('vent_move', end), 11):
                self.duct_exit = None
                a.vent_ready = a.now + 800
                return action
        if here in vents and vents[here]['allowed']:
            return a.pick(Decision('exit_vent', here), 11)

    def mind(self, a, cue):
        # The player's own number is a cyclic selector. A press isn't proof
        # of a new value. Wait for the next displayed value before pressing
        # again. Keep the allotted room throughout the tutorials and shop.
        if a.current:
            return self.hold(a)
        panel = cue.get('mind')
        if not panel or panel['kind'] == 'shop':
            self.turn = self.pick = self.previous = None
            return
        value = cue['selection']
        if panel != self.turn:
            self.turn, self.presses, self.previous = panel, 0, None
            if panel['kind'] == 'pick':
                pool = [1, 2, 2, 3, 3, 3]
                if self.last_pick in pool:
                    pool.remove(self.last_pick)
                self.pick = self.last_pick = a.rng.choice(pool)
            else:
                # In an all-pay auction save some points for later lots.
                # Vary bids even at equal value to avoid systematic ties.
                self.bid_count += 1
                budget, lot = panel['budget'], panel['lot']
                divisor = max(1, 4 - self.bid_count)
                worth = lot / 5 if divisor > 1 else 1
                self.pick = min(budget, 9, max(1, round(
                    budget / divisor * worth * a.rng.uniform(.76, 1.24))))
        if value == self.pick or value == self.previous or self.presses >= 9:
            return
        if panel['kind'] == 'pick' and (self.presses >= 3 or
                self.previous is not None and value < self.previous and self.previous < self.pick):
            self.pick = value
            return
        if a.now >= a.details.get('ability_at', 0) and (action := self.skill(a)):
            self.presses += 1
            self.previous = value
            return action

    def briefcase(self, a, meeting):
        # EHR addresses one case notice to this seat after the meeting opens.
        # There is no way to read a different player's case here.
        codes = a.details.get('codes', ())
        if 'case-full' in codes or 'case-empty' in codes:
            self.case = 'case-full' in codes
        if not self.cast_at:
            self.cast_at = a.now + a.rng.randint(9800, 13500)
        if (not meeting['can_vote'] or meeting['own_vote'] or meeting.get('ballot_phase') == 1
                or a.now < self.cast_at and meeting['seconds_left'] > 3):
            return
        own = a.v['player']
        living = [p['id'] for p in meeting['players'] if not p['dead'] and not p['disconnected']]
        if self.case and own in living:
            target = own
        elif others := [i for i in living if i != own]:
            target = a.rng.choice(others)
        else:
            return
        return a.pick(Decision('vote', target), 11)

    def skill(self, a, target=-1):
        if (a.p['basis'] != 'Phantom' or not a.p['ability_ready'] or a.s['blocked'] or
                a.p['invisible'] or a.now < self.next_skill):
            return
        if action := a.pick(Decision('vanish', target), 13):
            self.next_skill = a.now + 1450
            return action

    def strike(self, a, target):
        if (not target or not a.p['kill'] or a.s['blocked'] or a.now < self.next_contact or
                a.p['cooldown'] > 0 or a.now < a.details.get('attack_at', 0) or not 0 < target['distance'] + .001 <= a.p['range']):
            return
        if action := a.pick(Decision('kill', target['id']), 13):
            self.next_contact = a.now + 1450
            return action

    def chase(self, a, target, hit=True):
        if not target:
            return
        if hit and (action := self.strike(a, target)):
            return action
        # Staying alongside someone is enough. Do not resubmit a completed
        # follow every sample while an attack is cooling down.
        if hit and target['distance'] <= .65:
            return self.hold(a)
        return a.pick(Decision('follow', target['id']), 9)

    @staticmethod
    def work(a, racing=False):
        if not a.p['tasks']:
            return
        stages = {x['id']: x for x in a.details['tasks']}
        best = []
        for item in a.v['tasks']:
            progress = stages.get(item['id'])
            if (item['done'] or not progress or progress['submitted'] or progress['ready_at'] > a.now
                    or item['use'] == 2 or not 0 <= progress['stop'] < len(item['stops'])):
                continue
            spot = item['stops'][progress['stop']]
            d = Decision('task' if spot['reachable'] else 'to_task', item['id'], progress['stage'])
            if a.allowed(d):
                cost = maps.travel_distance(a.v, spot) if not spot['reachable'] else -1
                if racing:
                    # Only the last stage renews the clock. Prefer reachable
                    # finishes to starting a long chain or crossing an airlock.
                    remaining = max(0, progress['count'] - progress['stage'] - 1)
                    cost += min(remaining, 3) * 24
                    if remaining and (item['type'] in (8, 28, 42, 56) or
                                      a.v['field'].get('provider') == 'Submerged' and item['type'] == 130):
                        cost += 32  # A timer alone can consume several renewals.
                    if a.v['field']['map'] == 1 and a.v['field'].get('provider') == 'Stock':
                        lab = (3, 21)  # Reactor and Laboratory on MIRA HQ
                        if (a.v['area'] in ('Reactor', 'Laboratory')) != (spot['room'] in lab):
                            cost += 15
                best.append((cost, d))
        if best:
            d = min(best, key=lambda pair: pair[0])[1]
            if d.kind == 'task' and not a.settle():
                return ModePilot.hold(a)
            return a.pick(d, 6)

    def route_feedback(self, tick, outcome, detail):
        if outcome == 'confirmed':
            self.misses.clear()
            self.patrol_after = 0
        elif outcome == 'blocked' and detail == 'no-floor-route':
            self.misses = [when for when in self.misses[-5:] if tick - when <= 2400]
            self.misses.append(tick)
            if len(self.misses) >= 3:
                # Don't run a full floor search for every single room in
                # succession while stuck. A sighting or cue still wins.
                self.patrol_after = tick + min(1200, 300 * (len(self.misses) - 1))

    def travel(self, a, avoid=(), only=None, *, flee=False, bearing=None, compass=-1, search=False):
        if search:
            # Only mark rooms this seat actually visited. Remembering just
            # the last six destinations can strand a runner on one deck.
            for p in a.v['field']['places']:
                if p['name'] == a.v['area'] or distance(a.v, p) <= p['radius'] + .25:
                    self.searched[p['id']] = a.now
        if a.current and (not (avoid or flee or compass >= 0) or a.now < self.next_change):
            return
        direction = a.s['direction'] if not (avoid or flee) else -1
        if compass in range(8):
            direction = compass
        if (a.now < self.patrol_after and direction not in range(8) and
                not (avoid or flee or bearing or only)):
            return
        if bearing:
            length = max(.01, hypot(*bearing))
            bearing = (bearing[0]/length, bearing[1]/length)
        choices = maps.ordered_places(a.v['field'], (a.v['x'], a.v['y']), a.journeys,
                                      a.task_bias, avoid=avoid, direction=direction, heading=bearing)
        sweep = search and direction not in range(8) and not avoid
        if sweep:
            # Without a bearing, try unchecked rooms on either deck
            # before circling the nearest six. Preserve the normal cost
            # order within each group. Give a blocked route time to clear.
            def order(item):
                key = item[1]['id']
                last = self.searched.get(key)
                return (self.search_attempts.get(key, 0) > a.now,
                        -1 if last is None else last // 12000)
            choices.sort(key=order)
        for _, point in choices:
            if only is not None and point['id'] not in only:
                continue
            if action := a.pick(Decision('roam', point['id']), 8 if flee else 7 if avoid else 2):
                if sweep:
                    self.search_attempts[point['id']] = a.now + 18000
                self.next_change = a.now + 1600
                return action

    def snow(self, a, hand, seen):
        # Kill hands the other player a snowball. Aim by running towards a
        # visible rival. Wait for fresh personal counters between actions.
        if not hand:
            return self.travel(a, avoid=seen)
        coins, shop = hand['coins'], hand['shop']
        ready = a.now >= a.details.get('ability_at', 0)
        pending = set(a.details['awaiting'])
        if pending & {'sabotage', 'pet'}:
            return
        pet = (a.p['pet'] and a.s['pet_skill'] and not a.s['pet_attack'] and
               not a.s['blocked'] and a.allowed(Decision('pet')))
        def pay():
            if (a.details['pet'] and ready and pet and a.p['ability_ready'] and
                    a.now >= self.snow_pet_at):
                self.snow_pet_at = a.now + 2200
                return a.pick(Decision('pet'), 13)

        # Only use a displayed, enabled sabotage control to toggle the shop.
        toggle = None
        if a.p['sabotage'] and a.v['can_sabotage'] and not a.v['alarms'] and not a.s['blocked']:
            for system in (3, 21, 58, 7, 8, 57):
                if a.details['sabotages'] & (1 << system) and a.allowed(Decision('sabotage', system)):
                    toggle = Decision('sabotage', system)
                    break
        # Hidden settings imply an estimate from the default rules. Only
        # confirmed purchases change our estimate of the purse and refill.
        capacity = max(coins, min(20, (hand['capacity'] or 10) + self.snow_capacity))
        interval = max(1, (hand['interval'] or 5) - self.snow_speed)
        if shop:
            if a.current:
                return self.hold(a)
            if not a.settle() or 'vanish' in pending:
                return
            self.shop_cost[shop] = hand['cost']
            if not self.leave_shop_at:
                self.leave_shop_at = a.now + 28000
            if self.shop_goal == 3 and (interval <= 2 or coins < self.shop_cost[3]):
                self.shop_goal = 2
            if (not pet or a.now >= self.leave_shop_at or not self.shop_goal or
                    self.shop_goal == 2 and (capacity >= 20 or coins < self.shop_cost[2])):
                self.shop_goal = self.leave_shop_at = 0
                self.shop_at = a.now + 6500
                if toggle:
                    return a.pick(toggle, 13)
                return
            if self.shop_goal == shop:
                return pay()
            if ready:
                return self.skill(a)
            return
        self.leave_shop_at = 0
        if pet and coins == 20:
            if a.current:
                return self.hold(a)
            return pay() if a.settle() else None
        if (toggle and pet and a.details['pet'] and a.now >= self.shop_at and 'vanish' not in pending
                and capacity < 20 and coins >= min(capacity, 8)):
            # Buy space for a point first. Only invest in faster pickup
            # when our hand is actually empty and the upgrade is affordable.
            goal = 3 if not hand['balls'] and interval > 2 and coins >= self.shop_cost[3] else 2
            if coins >= self.shop_cost[goal]:
                if a.current:
                    return self.hold(a)
                if not a.settle():
                    return
                self.shop_goal = goal
                return a.pick(toggle, 13)

        # Already inside the follow radius? Move into open space for a new
        # run-up. Do not continuously resubmit an already completed route.
        active = a.current
        # The managed pilot checks the actual stride and the player's
        # aim again on receipt. A close crossing can be a better shot
        # than the person we are currently following.
        lane = a.details.get('snow_aim', -1)
        if (hand['balls'] and ready and a.now >= self.snow_space_until and
                'vanish' not in pending and lane >= 0 and
                any(p['id'] == lane and p['distance'] <= 4 for p in seen)):
            if action := self.skill(a, lane):
                return action
        if a.now < self.snow_space_until:
            if active and active['kind'] == 'follow':
                return self.hold(a)
            return self.travel(a, avoid=seen)
        if ('snow_aim' not in a.details and hand['balls'] and ready and active and active['kind'] == 'follow' and
                a.v['activity']['moving'] and any(p['id'] == active['target'] and
                .15 < p['distance'] <= 4 for p in seen)):
            if action := self.skill(a, active['target']):
                return action
        if hand['balls']:
            rival = next((p for p in seen if p['distance'] > .78 and
                not any(e['kind'] == 'vanish' and e['target'] == p['id'] for e in a.details['uncertain'])), None)
            if rival:
                return self.chase(a, rival, hit=False)
        if active and active['kind'] == 'follow':
            return self.hold(a)
        if seen:
            self.snow_space_until = a.now + a.rng.randint(540, 1020)
        return self.travel(a, avoid=seen)

    def beds(self, a, field, cue, target):
        # EHR shows a grace banner while each team must stay in its
        # starting room. The pilot knows the published base locations,
        # never whether an unobserved bed still exists or is protected.
        start = {q['id']: q for q in field['places'] if 110 <= q['id'] <= 113}
        for key, point in start.items():
            if distance(a.v, point) <= point['radius'] + .25:
                self.searched[key] = a.now
        if cue.get('selection', -1) in (-1, 1):
            if cue.get('selection') == 1:
                self.checked_sites.clear()
            return self.hold(a)
        if cue.get('selection', 0) >= 2:
            self.guard_bed_until = 0
        if a.now < self.guard_bed_until:
            return self.hold(a)
        if target and (attack := self.strike(a, target)):
            return attack
        beds = {q['id']: q for q in field['places'] if 116 <= q['id'] < 120}
        possible = [g for g in cue.get('goals', ()) if g['place'] in beds]
        fresh = [g for g in possible if g['place'] not in self.checked_sites]
        options = fresh or [g for g in possible if self.checked_sites[g['place']] <= a.now]
        for g in options:
            site = beds[g['place']]
            if distance(a.v, site) > site['radius']:
                continue
            if a.current:
                return self.hold(a)
            if not a.settle():
                return
            if (a.p['pet'] and a.details['pet'] and a.p['ability_ready'] and
                    a.s['pet_skill'] and not a.s['pet_attack'] and not a.s['blocked'] and
                    a.now >= a.details.get('ability_at', 0)):
                if action := a.pick(Decision('pet'), 13):
                    self.guard_bed_until = a.now + 5100
                    self.checked_sites[site['id']] = a.now + 34000
                    return action
            self.checked_sites[site['id']] = a.now + 25000
            return
        if target and (target['distance'] < 1.9 or not fresh):
            return self.chase(a, target)
        # A named bed or spawn is still a search when nobody is in
        # sight. Let repeated route failures cool off before planning
        # another full trip. A strike, defence or nearby bed wins above.
        if not target and not a.current and a.now < self.patrol_after:
            return
        # A notification can be missed. An unchecked bed on the far side
        # of a blocked passage then stays on the board forever. Search a
        # different corner during its retry window. Do not abandon that
        # search halfway up a ladder when the bed becomes eligible again.
        if a.current and a.current['kind'] == 'roam' and a.current['target'] in start:
            return
        available = any(a.allowed(Decision('roam', g['place'])) for g in fresh)
        if not available and start:
            # A bed may be nine units from its team's starting square.
            # Check each of those corners once before retrying stale bed
            # markers. A blocked path must not monopolise the search.
            unchecked = {key for key in start if key not in self.searched
                         and self.search_attempts.get(key, 0) <= a.now}
            if unchecked and not a.current:
                # If we have already tried that corner from far away,
                # try its public room entrance first. This also gives a
                # closed door time to clear. Never assume who is there.
                corners = {start[k]['room'] for k in unchecked
                           if a.failures[Decision('roam', k)] and distance(a.v, start[k]) > 4}
                near = {p['id'] for p in field['places'] if p['id'] < 110 and
                        p['room'] in corners and a.v['area'] != p['name'] and
                        self.search_attempts.get(p['id'], 0) <= a.now}
                action = (self.travel(a, only=near, search=True) if near else None) or (
                    self.travel(a, only=unchecked, search=True))
                if action:
                    self.search_attempts[action.target] = a.now + 18000
                    return action
        if options and (not fresh or available or a.current):
            return self.objective(a, field, dict(cue, goals=options))
        # After the beds fall there is no target marker. Search unchecked
        # rooms before circling the nearest bases and decon corridors again.
        # Only this player's own visits and failed approaches count.
        return self.travel(a, search=True)

    def objective(self, a, field, cue):
        places = {p['id']: p for p in field['places']}
        mode = field['mode']
        goals = [g for g in cue['goals'] if g['place'] in places]
        key = mode, cue.get('question'), tuple((g['place'], g['need'], g['answer']) for g in goals)
        if key != self.assignment:
            self.assignment, self.chosen = key, None
            if mode == 'Mingle':
                # Players reading the same board at the same spawn should
                # not leave in lockstep. Never delay an urgent crossing.
                self.read_by = a.now + (a.rng.randint(80, 420) if cue.get('selection', -1) >= 5 else 0)
            if mode == 'Quiz':
                self.consider_until = a.now + quiz_wait(a.v, cue.get('selection', -1),
                                                        [places[g['place']] for g in goals])
            self.crowded = None
            self.depart_at = 0
            a.language.routes.cancel(a.slot)
            a.priority = 0
            if a.current and a.current['kind'] == 'roam':
                return self.hold(a)
        if mode == 'Mingle':
            # Nobody can see another guest's destination. When a room is
            # one over capacity, give others time to volunteer to move. A
            # change on the public board cancels that individual's timer.
            here = next((g for g in goals if a.v['area'] == places[g['place']]['name']), None)
            if here and here['count'] > here['need']:
                openings = sum(max(0, g['need'] - g['count']) for g in goals if g['count'] >= 0)
                stamp = here['place'], here['count']
                if stamp != self.crowded:
                    self.crowded = stamp
                    # It can take several seconds for somebody to leave a big
                    # room and for the posted count to change. Only a fraction
                    # should volunteer immediately. On maps with inaccessible
                    # rooms, don't send four runners after one available seat.
                    excess = min(openings, here['count'] - here['need'])
                    free = [places[g['place']] for g in goals if g['count'] < g['need']]
                    mates = [other for other in a.v.get('nearby', ())
                             if other['id'] >= 0 and other['distance'] <= 3.2]
                    self.wait_for_neighbour = False
                    rank = 0
                    if free and mates and len(mates) + 1 <= here['count'] <= len(mates) + 2:
                        # The host or a runner may be just out of sight. Judge
                        # the nearest opening from visible neighbours alone.
                        # Leave a little room between the backups in case the
                        # board hasn't caught up with a volunteer yet.
                        def crossing(actor):
                            return min(distance(actor, pt) for pt in free), actor['color']
                        mine = crossing(a.v)
                        rank = sum(crossing(q) < mine for q in mates)
                        volunteer = rank < excess
                        self.wait_for_neighbour = not volunteer
                    else:
                        volunteer = a.rng.randrange(here['count']) < excess
                    delay = a.rng.randint(160, 760) if volunteer else a.rng.randint(2200, 4350)
                    if self.wait_for_neighbour:
                        delay += min(3600, 1350 * (rank - excess))
                    self.depart_at = a.now + delay
                # Shrink the window for another volunteer when a long
                # crossing is needed. Recheck the board before setting off.
                seconds = cue.get('selection', -1)
                if seconds >= 0:
                    nearest = min((distance(a.v, places[g['place']]) for g in goals
                                   if g['count'] < g['need']), default=0.)
                    reserve = 1.2 + nearest / max(1., a.v['walk']['speed'])
                    if seconds <= reserve + 1 and not self.wait_for_neighbour:
                        self.depart_at = min(self.depart_at, a.now + a.rng.randint(60, 430))
                if a.now < self.depart_at:
                    return self.hold(a)
            else:
                self.crowded = None
                if here and (here['count'] >= 0 or self.chosen in (None, here['place'])):
                    self.chosen = here['place']
                    return self.hold(a)
            if a.now < self.read_by and cue.get('selection', -1) >= 5:
                return
            goals = [g for g in goals if g['count'] < g['need']]
            if not goals:
                self.chosen = None
                return self.hold(a)
        # A settled answer stays chosen throughout its question, including
        # the movement receipt delay after entering the room. Arrival must
        # not disqualify that answer and trigger a different guess.
        # EHR underlines the answer in our current room. In particular
        # several corridors can count as Outside, far from its map marker.
        highlighted = next((g['place'] for g in goals if g['count'] == 1), None) if mode == 'Quiz' else None
        if mode == 'Quiz' and self.chosen is not None:
            p = places[self.chosen]
            if highlighted == self.chosen or distance(a.v, p) <= p['radius'] or a.v['area'] == p['name']:
                return self.hold(a)
            return a.pick(Decision('roam', self.chosen), 10)
        candidates = [places[g['place']] for g in goals
                      if a.allowed(Decision('roam', g['place'])) or
                      a.current and a.current['kind'] == 'roam' and a.current['target'] == g['place']]
        if not candidates:
            return
        if self.chosen not in [p['id'] for p in candidates]:
            if mode == 'Quiz' and a.language.worker and cue.get('question') and len(goals) >= 2:
                selected = self.answer(a, field, cue, goals, candidates)
                if not selected and a.now < self.consider_until:
                    return
                a.language.routes.cancel(a.slot)
                self.chosen = selected or a.rng.choice(candidates)['id']
            elif mode == 'Quiz':
                self.chosen = a.rng.choice(candidates)['id']
            else:
                if mode == 'Mingle':
                    # A room with four vacancies attracts more runners than
                    # a room with just one. Distance still matters to each.
                    spaces = {g['place']: g['need'] - max(0, g['count']) for g in goals}
                    weights = [spaces[q['id']] / (4 + distance(a.v, q))**2 for q in candidates]
                    self.chosen = a.rng.choices(candidates, weights=weights, k=1)[0]['id']
                else:
                    self.chosen = min(candidates, key=lambda p: distance(a.v, p) + a.rng.random() * 2.5)['id']
            a.priority = 0
        point = places[self.chosen]
        if highlighted == self.chosen or distance(a.v, point) <= point['radius'] or (
                mode not in ('CaptureTheFlag', 'Deathrace', 'KingOfTheZones') and
                a.v['area'] == point['name']):
            return self.hold(a)
        return a.pick(Decision('roam', self.chosen), 10)

    @staticmethod
    def answer(a, field, cue, goals, points):
        run, owner, gen, number, player = a.key
        opts = tuple(Option('roam', p['id'], 0, 0, p['id'], p['x'], p['y'], site=maps.label(p)) for p in points)
        answers = {g['place']: g['answer'] for g in goals}
        quiz = (cue['question'], tuple((o.site, answers[o.place]) for o in opts))
        ctx = Context(run, a.slot, owner, gen, number, player, a.life, a.role_key, 0, ship=maps.ship(field),
                      chart=maps.map_points(field), quiz=quiz)
        desk = a.language.routes
        origin = a.v['x'], a.v['y']
        job = desk.jobs.get(a.slot)
        if job and job.context == ctx and job.proposal:
            selected, receipt = desk.consider(ctx, opts, origin, (), choose=True)
            desk.take_intent(ctx)
            if selected:
                a.route_receipt = receipt
                return selected.target
        else:
            desk.consider(ctx, opts, origin, ())
