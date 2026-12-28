"""How automatic Classic effects change this player's choices on The Skeld."""
from math import atan2, hypot, pi

from private_social import Decision

ARROWS = {'Rabbit', 'Spiritualist', 'Scout', 'Sensor', 'Coroner', 'Mortician', 'Snitch', 'Tracker', 'Adventurer'}
SEEK_HELP = {'SuperStar', 'TimeManager', 'FortuneTeller', 'Insight', 'Decryptor', 'Enigma', 'Snitch'}
FIRST_TASK = {'TimeManager', 'LazyGuy', 'Grappler', 'Battery', 'Guardian', 'Helper', 'Marshall', 'Chef',
              'Stressed', 'Benefactor', 'Revenant', 'Speedrunner', 'Ignitor', 'SpeedBooster', 'Safeguard',
              'Snitch', 'Merchant', 'TaskManager', 'Electric', 'Rabbit', 'Workaholic', 'Express'}
BUSY_AREAS = frozenset((1, 2, 6, 7, 12))


def bearing(view, q):
    return round(atan2(q['y']-view['y'], q['x']-view['x']) * 4 / pi) % 8


def viable_neighbour(a):
    if not a.near:
        return False
    q = a.near[0]
    return (q['distance'] <= 1.6 and q['id'] not in a.allies and not q['ally'] and
            not any(o['id'] != q['id'] and o['distance'] <= q['distance']+.18 for o in a.v['nearby']))


class PassiveChoices:
    def fresh_effects(self):
        self.last_personal_done = None
        self.effect_at = self.disguise_alert = self.escort_until = -100000
        self.flash_at = -100000
        self.follow_until = self.next_clue = 0
        self.trail_lead = self.escort = -1
        self.last_bearing = -1
        self.hinted = set()

    def observe_effects(self):
        if self.v['dead'] or self.v['meeting']:
            return
        done = self.s['done']
        if self.last_personal_done is not None and done > self.last_personal_done:
            self.effect_at = self.now
        self.last_personal_done = done
        self.recent_duty = self.now - self.effect_at < 5200
        if ('death_flash' in self.flags and 'personal-flash' in self.cues and
                self.now - self.flash_at >= 1500 and 3 not in self.alarm):
            # The addressed pulse is ambiguous. Stay by a witness or find
            # company, without assuming a death or locating an unseen body.
            self.flash_at = self.now
            self.metrics['personal_flash'] += 1
        if 'shape-alert' in self.cues and self.role == 'Shiftguard':
            self.disguise_alert = self.now
        if self.role not in ARROWS and 'arrow' not in self.flags:
            return
        arrow = self.s['direction']
        if arrow < 0 or 'no_arrow' in self.flags:
            self.last_bearing = -1
            return
        if self.last_bearing < 0 and self.now >= self.next_clue:
            self.follow_until = self.now + (4400 if self.role == 'Rabbit' else 6800)
            self.next_clue = self.follow_until+7500
        self.last_bearing = arrow
        # Directions are leads. Do not resolve an arrow against hidden positions.
        if self.role in ('Sensor', 'Rabbit', 'Coroner') and (
                self.role == 'Sensor' and self.alarm or self.role == 'Rabbit' and self.recent_duty or
                self.role == 'Coroner' and self.trail_until > self.now):
            sector = [p for p in self.v['nearby'] if bearing(self.v, p) == arrow]
            if len(sector) == 1 and sector[0]['id'] >= 0:
                witness = sector[0]['id']
                if witness not in self.hinted and witness not in self.allies:
                    self.hinted.add(witness)
                    self.book.guesses[witness] += .75
                    self.trail_lead = witness

    def station_bias(self, task, step, station):
        role = self.role
        weight = 0.
        if role in FIRST_TASK or self.flags & {'rush', 'deadline', 'extra', 'recharge'}:
            # A shorter job unlocks the next personal or team effect earlier.
            left = step['count'] - step['stage']
            weight += max(0, left - 1) * (2.1 if role in ('Battery', 'Ignitor') and not self.has_charge else 1.2)
            if not step['stage'] and task.get('type') == 8:
                weight -= 2.4 if self.has_charge else 0  # Start the sample timer while doing other work.
        if role == 'Benefactor' and task.get('type') in (5, 12):
            weight -= 4.5  # Shared card swipe or wiring is likely to be used again.
        if role in ('Ankylosaurus', 'LazyGuy') or 'slow' in self.flags:
            weight += .4 * hypot(station['x'] - self.v['x'], station['y'] - self.v['y'])
        if role in ('Transmitter', 'Detour') and self.under_pressure and station['room'] in BUSY_AREAS:
            weight += 3.
        if role == 'Demolitionist' and self.v['vents']:
            weight -= min(4., min(hypot(q['x']-station['x'], q['y']-station['y']) for q in self.v['vents']))
        if role == 'Crewpostor':
            weight -= 3.8 * (station['room'] in BUSY_AREAS)
        if role == 'Haunter' and self.v['dead']:
            # Do the slow and busy work before exposing the last location.
            if self.s['total'] - self.s['done'] > 1:
                weight -= 2.3 * (station['room'] in BUSY_AREAS) + 1.8 * (step['count'] - step['stage'])
                if task.get('type') == 8 and not step['stage']:
                    weight -= 5.
            weight += 3 * sum(hypot(q['x']-station['x'], q['y']-station['y']) < 2.5 for q in self.v['nearby'])
        if role in SEEK_HELP and station['room'] in BUSY_AREAS:
            weight -= 1.9
        # Break a close tie before starting a walk. A pair of stationary
        # bystanders is enough to give a nearby free panel a slight edge.
        # This says nothing about what those players are doing. Never displace
        # work in reach, urgent duties, group roles or a model's own choice.
        if (not station.get('reachable', True) and not self.v['dead'] and not self.urgent and
                not self.alarm and not self.current and role not in SEEK_HELP and
                self.policy.approach not in ('group', 'bait', 'guard', 'escort', 'rush') and
                not self.flags.intersection(('group', 'bait', 'rush', 'deadline'))):
            crowd = sum(other.seen == self.now and other.heading == 'standing' and
                        hypot(other.x - station['x'], other.y - station['y']) < 1.15
                        for other in self.book.memory.visible.values())
            if crowd >= 2:
                weight += min(1.65, .56 * crowd)
        return weight

    def intervene(self):
        if self.v['dead'] or self.hostile or self.alarm & {3, 8, 21, 58} or self.v['bodies']:
            return
        role = self.role
        if (self.s['direction'] >= 0 and self.now < self.follow_until and self.last_bearing >= 0 and
                (role in ('Rabbit', 'Scout', 'Sensor', 'Spiritualist', 'Adventurer') or 'arrow' in self.flags) and
                not self.current and not self.under_pressure):
            return self.roam(direction=self.last_bearing)
        if 'distance' in self.flags:
            return
        if self.now - self.flash_at < 4400 and not self.current and not self.under_pressure:
            if not self.near:
                return self.roam(2)
            if self.near[0]['distance'] > 1.2:
                return Decision('follow', self.near[0]['id'])
        if role in ('Detour', 'Autocrat') and self.under_pressure and self.near:
            return None if self.current else self.roam(flee=True)
        if (role == 'Beacon' and self.dark or role == 'Bodyguard' or
                role in ('SuperStar', 'TimeManager') and self.under_pressure or
                role == 'Snitch' and self.s['total'] - self.s['done'] == 1 and self.under_pressure):
            # A short escort, interrupted by reports and critical alarms.
            choices = [q for q in self.near if self.suspicion(q['id']) < 1.2]
            if choices and self.now - self.escort_until > 6800:
                self.escort = min(choices, key=self.cover_priority)['id']
                self.escort_until = self.now + 4400
            if self.now < self.escort_until and any(p['id'] == self.escort and p['distance'] > 1.0 for p in choices):
                return Decision('follow', self.escort)
        if role in ('Guardian', 'Marshall') and self.finished and self.near and not self.current:
            # Use protection or a public reveal to accompany another player.
            q = min(self.near, key=lambda p: (self.suspicion(p['id']), p['distance']))
            if q['distance'] > 1.4:
                return Decision('follow', q['id'])
        if role == 'Safeguard' and self.recent_duty and self.under_pressure and self.enemies:
            q = max(self.enemies, key=lambda p: self.suspicion(p['id']))
            if q['distance'] > 1.3:
                return Decision('follow', q['id'])

    def advisory(self, alive, names):
        """Additional facts visible to this guest through an ability or notification."""
        if self.role in ('Doctor', 'Scientist') and self.fresh_death > 0 and 0 <= self.now-self.fresh_death < 24000:
            return ('death noticed on vitals before report',)
        if self.role in ('Bodyguard', 'Medic', 'Guardian', 'Crusader', 'Lawyer'):
            for i in (self.escort, self.previous_target):
                s = self.book.seen.get(i)
                if (s and i in alive and names.get(i) and self.debate.same_color(s) and
                        0 <= self.book.last_tick - s.tick < 5000 and s.room != 'the hall'):
                    return (f'recently near {names[i]} by {s.room}, brief sighting only',)
        if self.flash_at > 0 and self.now - self.flash_at < 20000:
            return ('brief visible flash before meeting',)
        if self.role == 'Shiftguard' and self.disguise_alert > 0 and self.now-self.disguise_alert < 35000:
            return ('recent shift alert, appearances may be misleading',)
        if self.role == 'TaskManager' and 'crew-close' in self.cues:
            return ('crew close to finishing tasks',)
        if self.role == 'Marshall' and self.finished:
            return ('your own tasks are complete',)
        if self.trail_lead in alive and names.get(self.trail_lead):
            return ('personal trail to check: ' + names[self.trail_lead],)
        return ()
