"""Async, recipient-scoped lobby conversation. One public message at a time."""
from __future__ import annotations

from collections import Counter
from dataclasses import dataclass
from hashlib import sha256
import json
import random
from shared_model_runtime import PromptBudgetExceeded
from shared_model_scheduler import ActorMemory, Scope
from private_models import ReplyTimes, origin
from private_memory import COLORS
from private_voice import plain, utterance, voice_prompt, original

def suit(message):
    color = message.get('color', -1)
    return COLORS[color] if type(color) is int and 0 <= color < len(COLORS) else ''


def lobby_thread(messages):
    # No pseudonyms, seat numbers or invented names. A line from an unknown
    # suit still reaches all of its listeners.
    return [(color + ': ' if (color := suit(m)) else '') + m['text'] for m in messages[-4:]]


def tag(line):
    return sha256(plain(line).encode('ascii')).digest()


@dataclass
class Turn:
    slot: str
    scene: tuple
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
    def __init__(self, worker, clock, *, seconds=5., rng=None, channel=None, busy=None):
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
        self.recent = []
        self.heard = {}
        self.pending = {}
        self.present = {}
        self.ready = {}

    def cancel(self, slot=None):
        t = self.turn
        if t and (slot is None or slot == t.slot):
            t.worker.forget(t.ticket)
            t.worker.invalidate(t.owner)
            self.turn = None

    def retire(self, slot):
        self.cancel(slot)
        self.personal.pop(slot, None)
        self.heard.pop(slot, None)
        self.pending.pop(slot, None)
        self.present.pop(slot, None)
        self.ready.pop(slot, None)

    def reset(self):
        self.cancel()
        self.scene = None
        self.personal.clear()
        self.heard.clear()
        self.pending.clear()
        self.present.clear()
        self.ready.clear()
        self.recent.clear()
        self.previous = ''
        self.next_turn = self.quiet_until = 0.
        self.burst = 0

    def status(self):
        return {'lobby_' + k: v for k, v in self.stats.items()}

    def queued(self, slot, action, line):
        if action and slot in self.personal:
            self.pending[slot] = action, self.personal[slot][0], line

    def observe(self, frame):
        slot = frame['slot']
        if slot not in self.pending:
            return
        action, key, line = self.pending[slot]
        for event in frame['events']:
            if event['action'] != action or event['kind'] != 'lobby_chat' or event['outcome'] == 'sent':
                continue
            del self.pending[slot]
            state = self.personal.get(slot)
            if event['outcome'] == 'confirmed' and state and state[0] == key and (
                    frame['run_id'], frame['round'], frame['owner'], frame['generation']) == key[:4]:
                self.personal[slot] = key, state[1], line
                self.stats['confirmed'] += 1
            return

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
        key = (*scene, frame['owner'], frame['generation'], window['player'], window['epoch'])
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
            if (t.scene, t.version) != (key, version):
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
                self.stats['rejected'] += 1
                return
            finally:
                t.worker.invalidate(t.owner)
            if not line:
                self.next_turn = now + .15
                self.stats['listened'] += 1
                return
            if (not original(line, t.context, lobby=True) or tag(line) in self.recent or
                    any(plain(m['text']) == plain(line) for m in messages)):
                self.next_turn = now + .55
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

        if now < self.next_turn or self.busy():
            return
        new = self.heard.get(slot) != (key, version)
        # Every guest gets the public question intact. No address parser,
        # reserved responder, or delay for other listeners. A new post can
        # also let the previous speaker take part again.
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
                self.ready[slot] = stamp, now + self.rng.uniform(.05, 1.1 if slot == self.previous else .78)
            if now < self.ready[slot][1]:
                return
        self.heard[slot] = key, version
        state = self.personal.get(slot)
        if not state or state[0] != key:
            state = self.personal[slot] = key, '', ''
        self.order += 1
        context = {'you': frame['label'], 'suit': suit(window), 'players': frame['occupied'],
                   'occasion': 'rematch lobby' if frame['round'] else 'waiting for a game to start',
                   'you said': [state[2]] if state[2] else [],
                   'public chat': lobby_thread(messages)}
        worker = self.channel.engine(slot) if self.channel else self.worker
        source = origin(self.channel.tag(slot)) if self.channel else 'qwen'
        try:
            data = voice_prompt(context, lobby=True, qwen=source == 'qwen')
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
        self.turn = Turn(slot, key, version, owner, ticket, self.order, now, until, context, worker, source)
        self.stats[source + '_requested'] += 1
        self.stats['requested'] += 1
