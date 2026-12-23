"""Multi-step Classic choices using only this actor's observations and receipts."""
from collections import Counter
from math import hypot

from private_social import Decision, ROOMS


class PersonalSequence:
    def reset_sequence(self):
        self.fireworks = []
        self.revenge = None
        self.duel_contacts = ()
        self.spreading_until = 0
        self.avenging = Counter()
        self.prepared = None
        self.morph_offer = self.morph_earned = -1

    def observe_sequence(self):
        role, view = self.role, self.v
        if view['dead'] or view['meeting']:
            self.duel_contacts = ()
            self.spreading_until = 0
            self.revenge = None
            return
        if role == 'Mycologist' and 'spores' in self.cues - self.last_cues:
            # Default delay is five seconds. The notice starts an approach,
            # never an attack. Only a personally displayed mark permits that.
            self.spreading_until = self.now + 5600
        if role == 'Simon' and any(x.get('badge') == 'instruction' for x in self.signs.values()):
            self.simon_marked = True
        if role == 'Rogue':
            if 'rogue-offer' in self.cues:
                self.morph_offer = self.meetings
            if 'rogue-complete' in self.cues and self.morph_offer == self.meetings:
                self.morph_earned = self.meetings
            if (0 <= self.morph_earned < self.meetings and 'morph-cooldown' not in self.cues and
                    not self.p['shifted']):
                self.cues.add('morph-ready')
        if role == 'Vengeance':
            if 'revenge-done' in self.cues:
                self.revenge = None
            if 'revenge-window' in self.cues and self.revenge is None:
                # The countdown does not identify the attacker. Look back to
                # the last visible contact BEFORE the forced relocation.
                close = [(i, area) for tick, i, area in self.duel_contacts if self.now-tick < 1750]
                if len(close) == 1 and close[0][0] >= 0:
                    self.revenge = close[0]
                else:
                    self.revenge = (-1, '')
            if self.revenge is not None:
                enemy, _ = self.revenge
                self.marked = {enemy} if enemy >= 0 else set()
            elif not self.last_position or hypot(view['x']-self.last_position[0],
                                                 view['y']-self.last_position[1]) <= 1.75:
                self.duel_contacts = tuple((self.now, q['id'], self.book.room)
                                           for q in view['nearby'] if q['distance'] <= 2.7)
        if role == 'VengefulRomantic':
            # Never consult the mod's private killer field. A near body
            # observation or multiple independent public claims can be wrong.
            scores = self.avenging.copy()
            for i, score in self.book.guesses.items():
                if score >= 2.7:
                    scores[i] += score
            witnesses = {(c.speaker, c.names[0]) for c in self.book.claims
                         if c.accuses and not c.question and len(c.names) == 1 and c.names[0] != c.speaker}
            for _, i in witnesses:
                scores[i] += 1.15
            leaders = scores.most_common(2)
            self.marked = set()
            if leaders and leaders[0][1] >= 3.25 and (len(leaders) == 1 or leaders[0][1]-leaders[1][1] >= 1):
                self.marked.add(leaders[0][0])
        if role == 'Postman':
            # Mail for an ambiguous name is never delivered by proximity.
            named = {i for i, s in self.signs.items() if s['designated']}
            self.marked = named if len(named) == 1 else set()
        if role in ('Ninja', 'Warlock', 'Undertaker', 'Simon'):
            if self.prepared and (self.now-self.prepared[1] > 47000 or 'curse-resolved' in self.cues):
                self.prepared = None

    def record_sequence(self, c, d, subject, tick):
        if self.role in ('Ninja', 'Undertaker', 'Warlock', 'Simon'):
            if c.verb == 'hit' and subject >= 0:
                self.prepared = subject, tick, self.point
            elif c.trigger in ('marked', 'remote_mark'):
                self.prepared = None
        if self.role == 'Fireworker' and c.trigger == 'firework':
            if 'fireworks-ready' in self.cues:
                self.fireworks.clear()
            elif len(self.fireworks) < 10:
                self.fireworks.append(self.point)

    def can_activate_mark(self):
        if not self.prepared:
            return False
        actor, tick, point = self.prepared
        dt = self.now - tick
        travel = hypot(self.v['x'] - point[0], self.v['y'] - point[1])
        if self.role == 'Simon':
            return self.simon_marked and dt >= 2400 and (len(self.visited) >= 2 or dt >= 8000)
        if dt < 2700 or self.p['shifted'] or self.p['invisible']:
            return False
        if self.role == 'Warlock':
            source = next((q for q in self.enemies if q['id'] == actor), None)
            if source:
                others = [q for q in self.near if q['id'] != actor]
                if not others:
                    return False
                closest = min(others, key=lambda q: hypot(q['x']-source['x'], q['y']-source['y']))
                return (closest in self.enemies and
                        hypot(closest['x']-source['x'], closest['y']-source['y']) < source['distance'])
            return travel > 4 and dt > 7300
        if self.role == 'Undertaker':
            return travel > 4 and not self.near and self.v['area'] != 'Cafeteria'
        return travel > 2.4 or dt > 7800

    def can_place_firework(self):
        distance = min((hypot(self.v['x']-x, self.v['y']-y) for x, y in self.fireworks), default=999)
        if 'fireworks-ready' in self.cues:
            return bool(self.fireworks) and distance > 5.2 and not self.near
        if 'fireworks-wait' in self.cues:
            return False
        remaining = next((int(w[10:]) for w in self.cues if w.startswith('fireworks-') and
                          w[10:].isdigit()), 0)
        return remaining > 0 and distance > 4 and self.v['area'] not in ('Hallway', '') and self.elapsed > 3400

    def lined_up(self, q):
        if not (q and self.aim and q['id'] == self.last_target and self.lone):
            return False
        # EHR tests from one unit behind the shooter's second position.
        dx, dy = self.v['x'] - self.aim[0], self.v['y'] - self.aim[1]
        norm = hypot(dx, dy)
        if norm < .35:
            return False
        dx, dy = dx/norm, dy/norm
        x, y = q['x'] - self.v['x'] + dx, q['y'] - self.v['y'] + dy
        return hypot(x, y) >= 1 and dx*x + dy*y >= .995 * hypot(x, y) and abs(x*dy - y*dx) < .49

    def sequence_goal(self):
        """Return (defer other choices, request) for a continuing personal action."""
        if self.v['dead'] or self.s['blocked']:
            return False, None
        relative = self.now - self.last_action
        if self.role == 'Mycologist' and self.now < self.spreading_until and not self.alarm:
            group = [q for q in self.enemies if q['id'] not in self.marked]
            if group:
                target = min(group, key=lambda q: q['distance'])
                if target['distance'] > 1.15:
                    return True, Decision('follow', target['id'])
                return True, Decision('cancel') if self.current else None
        if self.role == 'Sniper' and self.aim:
            q = next((t for t in self.enemies if t['id'] == self.last_target), None)
            if q and self.lined_up(q) and relative < 9500:
                return True, Decision('cancel') if self.current else None
            if q and relative < 8500 and q['distance'] > .8 and self.lone:
                return True, Decision('follow', q['id'])
        if self.role in ('Warlock', 'Ninja', 'Undertaker') and self.prepared:
            # Move away from the mark. Do not walk back and keep tagging it.
            return True, None if self.current else self.roam(flee=True)
        if self.role == 'Vengeance' and self.revenge is not None:
            i, where = self.revenge
            if i >= 0:
                if any(q['id'] == i and q['distance'] > .75 for q in self.enemies):
                    return True, Decision('follow', i)
                if where in ROOMS[1:] and self.book.room != where and not self.current:
                    return True, self.roam(ROOMS.index(where))
        if self.role == 'Rogue':
            if 'rogue-repair' in self.cues and self.alarm:
                return True, self.repair()
            if 'rogue-button' in self.cues and not self.alarm:
                button = self.call()
                if button:
                    return True, button
            if 'rogue-run' in self.cues:
                return True, None if self.current else self.roam()
            if 'rogue-room' in self.cues and self.s['region'] in range(1, 15):
                if self.book.room != ROOMS[self.s['region']]:
                    return True, self.roam(self.s['region'])
            if 'rogue-person' in self.cues and len(self.marked) == 1:
                target = next(iter(self.marked))
                if any(q['id'] == target and q['distance'] > .85 for q in self.enemies):
                    return True, Decision('follow', target)
        return False, None
