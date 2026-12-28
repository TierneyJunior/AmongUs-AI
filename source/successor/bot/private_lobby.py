"""Async, recipient-scoped lobby conversation. One public message at a time."""
from __future__ import annotations

from collections import Counter
import private_maps as maps
from dataclasses import dataclass
from hashlib import sha256
import json
import random
from shared_model_runtime import PromptBudgetExceeded
from shared_model_scheduler import ActorMemory, Scope
from private_models import ReplyTimes, origin
from private_memory import COLORS
from private_voice import plain, utterance, voice_prompt, screen_reason, lobby_call, lobby_key, seat_count, writing_habit

def suit(message):
    color = message.get('color', -1)
    return COLORS[color] if type(color) is int and 0 <= color < len(COLORS) else ''


def lobby_thread(messages, own='', after=-1, color='', *, earlier=()):
    # The game sends other players' posts here. Restore our own confirmed
    # text at the sequence it replied to, never at the time the ack arrived.
    # No message or ordering information is shared between listeners.
    posts = [(m.get('sequence', 0), (suit(m) + ': ' if suit(m) else '') + m['text'])
             for m in messages]
    prefix = color + ': ' if color else ''
    posts.extend((seq, prefix + line) for seq, line in earlier)
    if own:
        posts.append((after, prefix + own))
    # Stable at a tie. An incoming line precedes its answers, and two of
    # our replies to the same version retain their actual delivery order.
    posts.sort(key=lambda p: p[0])
    return [line for _, line in posts[-6:]]


def tag(line):
    return sha256(lobby_key(line).encode('ascii')).digest()


def reaction(window, label, previous, rng):
    # Someone called by name often types sooner. Still a race, including
    # the previous speaker. Never route the post or reserve an answer.
    lines = window['messages']
    words = plain(lines[-1]['text']).split() if lines else []
    names = (suit(window).casefold(), label.casefold())
    asked = lobby_call(lines[-1]['text']) if lines else ''
    if asked and asked not in (suit(window), label):
        # Give the person being asked a head start in a busy room. The
        # intervals overlap so a bystander can still chime in first.
        return rng.uniform(.18, 1.18 if previous else .98)
    if asked or words and (words[0] in names or
                  len(words) > 1 and words[0] in ('hey', 'yo', 'but', 'so', 'wait', 'ok', 'nah') and words[1] in names):
        return rng.uniform(.02, .24)
    return rng.uniform(.05, 1.1 if previous else .78)


@dataclass
class Turn:
    slot: str
    scene: tuple
    setting: tuple
    version: int
    owner: object
    ticket: object
    sequence: int
    sent: float
    until: float
    context: dict
    worker: object
    source: str


class LobbyDesk:
    def __init__(self, worker, clock, *, seconds=5., rng=None, channel=None, busy=None, embedded=False,
                 rematch_room=None, rematch_counts=None, saved_round=None):
        self.saved_round = saved_round
        self.rematch_room = rematch_room
        self.rematch_counts = rematch_counts
        self.embedded = embedded
        self.worker, self.clock, self.seconds = worker, clock, seconds
        self.rng = rng or random.Random()
        self.channel = channel
        self.busy = busy or (lambda: self.worker.snapshot().inflight)
        self.source = ''
        self.turn: Turn | None = None
        self.stats = Counter()
        self.times = ReplyTimes()
        self.order = self.burst = 0
        self.next_turn = self.quiet_until = 0.
        self.previous = ''
        self.scene = None
        self.personal = {}
        self.recall = {}
        self.recent = []
        self.heard = {}
        self.pending = {}
        self.present = {}
        self.ready = {}
        self.rest = {}

    def cancel(self, slot=None):
        t = self.turn
        if t and (slot is None or slot == t.slot):
            t.worker.forget(t.ticket)
            t.worker.invalidate(t.owner)
            self.turn = None

    def retire(self, slot):
        self.cancel(slot)
        self.personal.pop(slot, None)
        self.recall.pop(slot, None)
        self.heard.pop(slot, None)
        self.pending.pop(slot, None)
        self.present.pop(slot, None)
        self.ready.pop(slot, None)
        self.rest.pop(slot, None)

    def reset(self):
        self.cancel()
        self.scene = None
        self.personal.clear()
        self.recall.clear()
        self.heard.clear()
        self.pending.clear()
        self.present.clear()
        self.ready.clear()
        self.rest.clear()
        self.recent.clear()
        self.previous = ''
        self.next_turn = self.quiet_until = 0.
        self.burst = 0

    def status(self):
        return {'lobby_' + k: v for k, v in self.stats.items()}

    def queued(self, slot, action, line):
        if action and slot in self.personal and slot in self.heard:
            self.pending[slot] = action, *self.heard[slot], line

    def observe(self, frame):
        slot = frame['slot']
        if slot not in self.pending:
            return
        action, key, version, line = self.pending[slot]
        for event in frame['events']:
            if event['action'] != action or event['kind'] != 'lobby_chat' or event['outcome'] == 'sent':
                continue
            del self.pending[slot]
            state = self.personal.get(slot)
            if event['outcome'] == 'confirmed' and state and state[0] == key and (
                    frame['run_id'], frame['round'], frame['owner'], frame['generation']) == key[:4]:
                self.personal[slot] = key, version, line
                self.recall[slot] = (self.recall.get(slot, []) + [(version, self.clock(), line)])[-3:]
                self.stats['confirmed'] += 1
            return

    def recent_posts(self, slot, key, version, now):
        state = self.personal.get(slot)
        if not state or state[0] != key:
            self.personal[slot] = key, -1, ''
            self.recall.pop(slot, None)
        # A question can refer back past a clarification. Remember only
        # what this seat successfully posted in this incarnation of the room.
        history = [(seq, at, text) for seq, at, text in self.recall.get(slot, ())
                   if 0 <= now-at <= 75 and seq <= version]
        self.recall[slot] = history
        if not history:
            self.personal[slot] = key, -1, ''
        return [(seq, line) for seq, _, line in history]

    def recall_match(self, context, number, slot, messages, history):
        """Retrieve this seat's own finish, never another guest's match history."""
        recent = set(plain(messages[-1]['text']).split()) if messages else set()
        earlier = recent.intersection(('last', 'earlier', 'previous', 'before', 'ago'))
        if number and self.rematch_room and (not messages and not history or earlier or
                                            recent.intersection(('again', 'rematch'))):
            room = self.rematch_room(number, slot)
            if room:
                context['room last round'] = room
            if self.rematch_counts:
                context['my totals'] = self.rematch_counts(number, slot)
            if room or context.get('my totals'):
                return
        # On a fresh launch we can answer an explicit question about an
        # earlier match without implying the same people played in it.
        if self.saved_round and earlier and recent.intersection(('round', 'game', 'match', 'session')):
            if saved := self.saved_round(slot):
                context['occasion'] = 'saved game lobby'
                context['room last round'], context['my totals'] = saved

    def visit(self, frame):
        slot, now = frame['slot'], self.clock()
        window = frame.get('lobby_voice')
        if not self.worker or not window or frame['phase'] != 'lobby' or frame['paused'] or not frame['permission']:
            self.cancel(slot)
            self.present.pop(slot, None)
            return
        scene = frame['run_id'], frame['round']
        if self.scene != scene:
            self.reset()
            self.scene = scene
        key = (*scene, frame['owner'], frame['generation'], window['player'], window['epoch'], suit(window))
        setting = window.get('map', 0), window.get('mode', 0)
        version = window['version']
        messages = window['messages']
        self.present[slot] = now
        t = self.turn
        if t and now >= t.until:
            self.cancel()
            self.stats['expired'] += 1
            self.next_turn = now + 1.5
            return
        if t:
            if t.slot != slot:
                return
            # A map/mode change can invalidate a draft without a chat post.
            # Keep the actual conversation and the player's own history.
            if ((t.scene, t.setting, t.version) != (key, setting, version) or
                    (t.context['players'], t.context['capacity']) != (frame['occupied'], frame.get('capacity'))
                    and seat_count(t.context)):
                self.cancel()
                self.stats['stale'] += 1
                self.next_turn = now + .7
                return
            answer = t.worker.take(t.ticket)
            if answer is None:
                return
            self.turn = None
            self.next_turn = now + self.rng.uniform(2.5, 4.6)
            try:
                if (answer.status != 'accepted' or answer.owner is not t.owner or
                        answer.sequence != t.sequence or not t.worker.is_current(t.owner)):
                    raise ValueError
                line = utterance(json.loads(answer.data), True)
                self.stats['generated'] += 1
                self.stats['last_ms'] = round((now - t.sent)*1000)
                self.times.add(self.stats['last_ms'])
            except (TypeError, ValueError):
                if messages and answer.status == 'accepted':
                    self.next_turn = now + .55
                    self.rest[slot] = now + self.rng.uniform(6., 10.)
                self.stats['rejected'] += 1
                return
            finally:
                t.worker.invalidate(t.owner)
            if not line:
                self.next_turn = now + .15
                self.rest[slot] = now + self.rng.uniform(10., 17.)
                self.stats['listened'] += 1
                return
            reason = screen_reason(line, t.context, lobby=True)
            if (reason or tag(line) in self.recent or any(plain(m['text']) == plain(line) for m in messages)):
                self.stats['screened_' + (reason or 'repeat')] += 1
                self.next_turn = now + .55
                self.rest[slot] = now + self.rng.uniform(9., 14.)
                self.stats['repeats'] += 1
                return
            self.previous = slot
            self.source = t.source
            self.stats[t.source + '_spoken'] += 1
            self.recent = (self.recent + [tag(line)])[-12:]
            self.burst += 1
            if self.burst >= 2 and self.rng.random() < min(1., .18 * (self.burst - 1)):
                self.burst = 0
                self.quiet_until = now + self.rng.uniform(13., 22.)
            return line

        new = self.heard.get(slot) != (key, version)
        if now < self.next_turn or self.busy():
            return
        # A late arrival has no earlier chat. Give them time to hear a
        # reply rather than starting a second conversation over the first.
        if not messages and self.recent and now < self.next_turn + 5.:
            return
        # Don't regenerate an unanswered post on each pass if this player
        # just listened. A changed thread always opens the floor again.
        if not new and now < self.rest.get(slot, 0.):
            return
        if slot == self.previous and now < self.next_turn + 4 and not (new and messages):
            return
        # Timing may depend on a new public line. Never insert another
        # player's prompt, memory, response or private role in this request.
        if now < self.quiet_until and not (new and messages and tag(messages[-1]['text']) not in self.recent):
            return
        # Race independent reaction times on a changing topic, including
        # the previous speaker. No list to advance when somebody leaves.
        if any(other != slot and now-at < 1.2 for other, at in self.present.items()):
            stamp = key, version, self.order
            if slot not in self.ready or self.ready[slot][0] != stamp:
                self.ready[slot] = stamp, now + reaction(window, frame['label'], slot == self.previous, self.rng)
            if now < self.ready[slot][1]:
                return
        self.heard[slot] = key, version
        history = self.recent_posts(slot, key, version, now)
        self.order += 1
        context = {'you': frame['label'], 'suit': suit(window), 'players': frame['occupied'],
                   'ship': maps.lobby_ship(setting[0]), 'mode': maps.MODES[setting[1]],
                   'capacity': frame.get('capacity'),
                   'occasion': 'rematch lobby' if frame['round'] else 'waiting for a game to start',
                   'you said': [line for _, line in history],
                   'public chat': lobby_thread(messages, color=suit(window), earlier=history)}
        self.recall_match(context, frame['round'], slot, messages, history)
        worker = self.channel.engine(slot) if self.channel else self.worker
        source = origin(self.channel.tag(slot)) if self.channel else 'qwen'
        try:
            data = voice_prompt(context, lobby=True, qwen=source == 'qwen', embedded=self.embedded,
                                hand=writing_habit(frame['run_id'], slot, frame['generation']))
        except PromptBudgetExceeded:
            self.stats['rejected'] += 1
            self.next_turn = now + 1.5
            return
        scope = Scope(frame['run_id'], 'lobby-'+str(frame['round']),
                      f"{slot}-{frame['owner']}-{frame['generation']}")
        owner = worker.register(scope)
        until = now + self.seconds
        ticket = worker.submit(owner, self.order, ActorMemory(owner, data), deadline=until).ticket
        if ticket is None:
            worker.invalidate(owner)
            self.next_turn = now + 1.5
            return
        self.turn = Turn(slot, key, setting, version, owner, ticket, self.order, now, until, context, worker, source)
        self.stats[source + '_requested'] += 1
        self.stats['requested'] += 1
