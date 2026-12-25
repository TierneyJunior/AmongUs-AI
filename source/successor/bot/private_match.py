"""Manual private Classic operator for a matching assisted host. Starts with zero guests."""
from __future__ import annotations

import asyncio
from collections import Counter, deque
import hashlib
import json
from pathlib import Path
from queue import Queue
import shutil
from threading import Event
from time import monotonic, sleep

from independent_runtime import IndependentRuntimeConfig, IndependentRuntimeError, IndependentRuntimeSession
from private_crew import PrivateCrew
from private_orbit import Orbit
from private_language import LanguageDesk, MODELS, PACING
from private_models import BUILTIN, inventory, preset, restored
from private_player import Player, ROUTES
from private_voice import ROLE_TEXT

TARGET = 'PC 2026.12.1 / EHR 8.1.2'
RUNTIME = Path('bin/HeadlessRuntimeHost/release/HeadlessRuntimeHost.dll')
HELPER = Path('helper/EHRAI.PrivateHost.dll')


class RoomClosed(Exception):
    """The original Local host explicitly ended this room."""


class ReturnExpired(Exception):
    """The host stayed on results past the private return window."""


def digest(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest().upper()


def inspect_build(build):
    manifest = build / 'candidate.json'
    data = json.loads(manifest.read_text(encoding='utf-8-sig'))
    if data.get('edition') == 'cockpit':
        root = build.parents[1]
        receipt = json.loads((root/'install.json').read_bytes())
        helper = root.parent/'BepInEx/plugins/EHRAI.PrivateHost.dll'
        data['helper'] = receipt['plugin'].upper()
    else:
        helper = build / HELPER
    if (data.get('privateMatch') != 5 or data.get('target') != TARGET or
            data.get('status') != 'compiled-only' or digest(helper) != data['helper']):
        raise ValueError('Profile mismatch')
    dll = build / RUNTIME
    pinned = {Path(e['name']): e['sha256'] for e in data['outputs']}
    if RUNTIME not in pinned or {f.relative_to(build): digest(f) for f in dll.parent.iterdir() if f.is_file()} != {
            f: sha for f, sha in pinned.items() if f.parent == RUNTIME.parent}:
        raise ValueError('Runtime mismatch')
    source = Path(__file__).resolve().parents[1]
    needed = {Path(e['name']): e['sha256'] for e in data['inputs'] if Path(e['name']).parts[0] == 'bot'}
    for f in [*Path(__file__).parent.glob('*.py'), *Path(__file__).parent.joinpath('data').rglob('*.tsv'),
              *Path(__file__).parent.joinpath('data').rglob('*.json')]:
        if needed.get(f.relative_to(source)) != digest(f):
            raise ValueError('Controller mismatch')
    return dict(revision=data['baseCommit'], profile=TARGET, protocol=data['privateMatch'],
                manifest=digest(manifest), runtime=digest(dll), helper=data['helper'])


def record_json(path, value):
    pending = path.with_suffix('.tmp')
    pending.write_text(json.dumps(value, indent=2, sort_keys=True), encoding='utf-8')
    pending.replace(path)


class Journal:
    """Record outcomes, never contents, commands, locations, private votes or participant names."""
    def __init__(self, path, identity):
        path.mkdir(parents=True, exist_ok=False)
        self.path, self.identity = path, identity
        self.orbit = None
        self.start = monotonic()
        self.phases = {}
        self.stats = {}
        self.results = {}
        self.model_actions = {}
        self.languages = {}
        self.previous_model = {}
        self.current_round = 0
        self.returns = {}
        self.dirty = set()
        self.log = (path / 'events.jsonl').open('x', encoding='utf-8')
        self.started = False
        self.dropped = 0
        self.last_save = self.last_event = 0
        self.blocked = {}
        self.rate = Counter()
        self.record('controller', event='start', **identity)

    def record(self, slot, **payload):
        # At most one pending source per seat and kind, even if the
        # event log is full. Never retain a vote label or destination.
        if payload.get('event') in ('ballot','destination') and payload.get('outcome') == 'queued':
            kind = 'vote' if payload['event'] == 'ballot' else payload.get('kind')
            if (kind == 'vote' or kind in ROUTES) and slot in self.phases:
                self.model_actions.pop((slot,kind), None)
                source = payload.get('source')
                model = source in (('qwen','lfm','other') if kind=='vote' else ('model','plan'))
                if model and payload.get('action'):
                    self.model_actions[slot,kind] = self.phases[slot][0], payload['round'], payload['action']
        if self.log.tell() > 12_000_000:
            self.dropped += 1
            return
        row = dict(ms=int((monotonic()-self.start)*1000), slot=slot, **payload)
        self.log.write(json.dumps(row, separators=(',', ':'), ensure_ascii=True) + '\n')
        if monotonic() - self.last_event > .5:
            self.last_event = monotonic()
            self.log.flush()

    def event(self, slot, code):
        self.record(slot, event=code)

    def observe(self, f):
        if self.orbit:
            self.orbit.observe(f)
        slot = f['slot']
        phase = (f['generation'], f['round'], f['phase'], f['status'], f['owned'], f['fault'])
        if self.phases.get(slot) != phase:
            self.phases[slot] = phase
            self.record(slot, event='state', generation=f['generation'], round=f['round'],
                        phase=f['phase'], status=f['status'], owned=f['owned'], fault=f['fault'],
                        occupied=f['occupied'], capacity=f['capacity'], ready=f['ready_requested'])
        for e in f['events']:
            number = e['round']
            if e['kind'] == 'link':
                # Operational diagnostics never count as a guest action.
                self.record(slot, event='link', round=number, tick=e['tick'],
                            outcome=e['outcome'], detail=e['detail'])
                continue
            # A newly attached operator can see the previous ship number in
            # the lobby. Only start a round ledger on this group's own Ready.
            if e['kind'] == 'ready' and e['outcome'] == 'sent' and number > 0:
                self.current_round = max(self.current_round, number)
                self.stats.setdefault(number, {})
            if number in self.stats and not e['kind'].startswith('lobby_') and (e['kind'] not in ('appearance', 'binding', 'join') or
                                        slot in self.results.get(number, {})):
                row = self.stats.setdefault(number, {}).setdefault(slot, Counter())
                row[f"{e['kind']}.{e['outcome']}"] += 1
                key = slot, e['kind']
                if (e['outcome'] in ('confirmed','blocked','cancelled','expired','unknown') and
                        self.model_actions.get(key) == (f['generation'], number, e.get('action'))):
                    del self.model_actions[key]
                    if e['outcome'] == 'confirmed':
                        row['model_votes' if e['kind']=='vote' else 'model_stops'] += 1
                self.dirty.add(number)
                if e['kind'] == 'binding' and e['outcome'] == 'confirmed':
                    self.returns.setdefault(number, {})[slot] = f['generation']
            if e['kind'] == 'end' and e['outcome'] == 'confirmed':
                self.results.setdefault(number, {})[slot] = e['detail']
                if self.orbit:
                    self.orbit.end(self, number, slot)
            if e['kind'] == 'move' and e['outcome'] == 'sent':
                continue
            self.record(slot, event='action', **e)

    def debrief(self):
        # Called only while back in the lobby. Count confirmed actions from
        # seats with their own end event. No current match, role or guest IDs.
        number = max((n for n, group in self.results.items() if group and n in self.stats), default=0)
        if not number:
            return (0,) * 10
        seats = [self.stats[number].get(s, {}) for s in self.results[number]]
        def count(key):
            return sum(s.get(key, 0) for s in seats)
        speakers = sum(s.get('chat.confirmed',0) > 0 for s in seats)
        return (number, len(seats), count('task.confirmed'), count('chat.confirmed'),
                count('vote.confirmed'), count('report.confirmed'), speakers, count('model_votes'),
                sum(count(k + '.confirmed') for k in ROUTES), count('model_stops'))

    def counts(self, player, number):
        if number not in self.stats or not player.key or player.key[3] != number or not player.debate:
            return
        self.dirty.add(number)
        row = self.stats.setdefault(number, {}).setdefault(player.slot, Counter())
        for tag in ('after_meeting', 'role_changes', 'relocated', 'model_walks', 'model_arrivals',
                    'changed_walks', 'walk_discontinuities', 'walk_sample_ms', 'walk_stops',
                    'walk_intervals', 'walk_still_ms', 'walk_longest_ms', 'walk_no_surface_ms',
                    'walk_settling_ms', 'walk_settled_ms', 'walk_pauses_500ms',
                    'walk_pauses_1000ms', 'walk_turn_samples', 'walk_reversals', 'walk_stalls',
                    'walk_stalled_ms', 'walk_stalled_no_surface_ms', 'walk_max_stall_ms'):
            if player.metrics[tag]:
                row[tag] = player.metrics[tag]
        for tag in ('heard', 'challenge', 'answered', 'spoken', 'contradiction'):
            if player.debate.metrics[tag]:
                row[tag] = max(row[tag], player.debate.metrics[tag])

    def model_checkpoint(self, model, *, reset=False):
        # Counters restart if the operator explicitly switches models.
        if self.current_round:
            data = self.languages.setdefault(self.current_round, {})
            counts = data.setdefault(model['model'], Counter())
            for name in ('requests', 'used', 'fallback', 'expired', 'retired', 'rejected',
                         'route_requests', 'route_replies', 'route_choices', 'route_changed',
                         'route_second_plans', 'route_second_choices', 'route_carried', 'route_resumed',
                         'route_expired', 'route_rejected', 'route_fallback', 'route_single',
                         'route_bad_proposals', 'route_unavailable', 'route_pauses', 'route_missed_fork',
                         'route_holds', 'route_follows', 'camera_offers', 'camera_choices',
                         'camera_leads', 'camera_investigations',
                         'opening_requests', 'opening_replies', 'opening_choices',
                         'approach_requests', 'approach_replies', 'approach_choices',
                         *(k for k in model if k.startswith('decision_') and k != 'decision_last_ms')):
                counts[name] += max(0, model.get(name, 0) - self.previous_model.get(name, 0))
            if model.get('requests', 0) > self.previous_model.get('requests', 0) or model.get(
                    'used', 0) > self.previous_model.get('used', 0):
                counts['last_ms'] = model.get('last_ms', 0)
            self.dirty.add(self.current_round)
        self.previous_model = {} if reset else model.copy()

    def _snapshot(self, filename, value, final):
        # Windows readers can briefly prevent an atomic replacement.
        # Keep the previous complete snapshot, then coalesce changes on
        # the next scheduled save. Never sleep while guests are active.
        path = self.path / filename
        if not final and self.blocked.get(filename, 0) >= 4:
            return False
        for delay in ((0., .04, .12, .24) if final else (0.,)):
            if delay:
                sleep(delay)
            try:
                record_json(path, value)
            except PermissionError:
                count = self.blocked.get(filename, 0) + 1
                self.blocked[filename] = count
                if count in (1, 4):
                    self.record('controller', event='checkpoint-busy', file=filename, attempt=count)
            else:
                if self.blocked.pop(filename, None):
                    self.record('controller', event='checkpoint-restored', file=filename)
                return True
        return False

    def save(self, model, final=False):
        self.model_checkpoint(model)
        if not final and monotonic() - self.last_save < 4:
            return
        self.log.flush()
        self.last_save = monotonic()
        for number in sorted(self.dirty):
            data = self.stats[number]
            if self._snapshot(f'round-{number}.json',
                        dict(round=number, build=self.identity['manifest'], public_release=False,
                             counters=data, results=self.results.get(number, {}),
                             lobby_generations=self.returns.get(number, {}), language=self.languages.get(number, {}),
                             review='effect-and-return-review-required'), final):
                self.dirty.discard(number)
        self._snapshot('language.json', model, final)

    def finish(self, report):
        if self.blocked and not report.get('failure'):
            report['failure'] = 'checkpoint-busy'
        report.update(dropped=self.dropped, elapsed_seconds=round(monotonic()-self.start, 2),
                      public_release=False, private_match_review='required', **self.identity)
        self.record('controller', event='stopped', **report)
        self.log.close()
        record_json(self.path / 'cleanup.json', report)


class LiveCrew(PrivateCrew):
    def __init__(self, session, log, language, publish, *, voices=None, saved=None):
        super().__init__(session, log.event)
        self.log, self.language, self.publish = log, language, publish
        self.voices, self.saved = voices, saved
        self.stale_voices = saved is not None and not restored(saved, language.installed)
        self.seats = {}
        self.players = {}
        self.running = False
        self.notice = 'Joined the Local lobby. Add AI guests manually.'
        self.problem = ''
        self.lobby = None
        self.halts = set()
        self.last_lobby = self.last_publish = 0.
        self.last_turn = self.gaps = 0
        self.rotation = deque()
        self.batch = 0
        self.link_losses = {}
        self.missing_since = {}
        self.warned = set()
        self.return_since = None

    async def join_view(self, frame, lobby, interrupted):
        self.lobby = lobby
        self.capture(frame)
        self.status()
        if (not self.running or not self.language.worker or interrupted() or
                not lobby.available or frame['phase'] != 'lobby' or frame['closed'] or frame['fault']):
            return
        # Admission is serialized and can last a minute in a full room.
        # Service just one already admitted speaker on each poll.
        stage = self.language.lobby
        if stage.turn and stage.turn.slot in self.owned:
            slot = stage.turn.slot
        else:
            slots = [i for i in self.owned if i != frame['slot']]
            if not slots or monotonic() < stage.next_turn:
                return
            slot = stage.rng.choice(slots)
        other = await self.session.match_view(slot)
        self.capture(other)
        await self.lobby_voice(other, interrupted)

    async def lobby_voice(self, f, interrupted):
        if f['phase'] != 'lobby' or not self.running or f['closed'] or f['fault'] or interrupted():
            self.language.lobby.retire(f['slot'])
            return
        stage = self.language.lobby
        before = stage.turn
        line = stage.visit(f)
        # One local hint on starting a reply. No text, no waiting for
        # inference and no reuse of this permission to publish the result.
        if stage.turn is not None and stage.turn is not before and stage.turn.slot == f['slot']:
            if not interrupted():
                await self.session.match_input(f, 'lobby_typing')
            return
        if line and not interrupted():
            outcome, action = await self.session.match_input(f, 'lobby_chat', text=line)
            self.language.lobby.queued(f['slot'], action, line)
            self.log.record(f['slot'], event='lobby-speech', round=f['round'], action=action,
                            outcome=outcome, source=self.language.lobby.source)

    def capture(self, f):
        self.log.observe(f)
        self.language.lobby.observe(f)
        slot = f['slot']
        # A confirmed close from this bound host outranks the attendant
        # peer disconnect. An unconfirmed mass disconnect still fails.
        if f['lost_host'] and any(e['kind'] == 'room' and e['outcome'] == 'closed' for e in f['events']):
            raise RoomClosed
        if f['fault']=='transport-RemoteDisconnected' and slot not in self.link_losses:
            now = monotonic()
            self.link_losses[slot] = now
            simultaneous = sum(now-t<1.5 for t in self.link_losses.values())
            if simultaneous >= 2 and all(now-self.link_losses.get(k, -100.)<1.5 for k in self.owned):
                self.log.record('controller',event='group-link-loss', guests=simultaneous, phase=f['phase'])
                raise IndependentRuntimeError('group-disconnected')
        if f['lost_host'] or f['fault'] in ('host-replaced', 'owner-conflict', 'public-room', 'wrong-room'):
            raise IndependentRuntimeError('lost-local-authority')
        if f['fault'] == 'shutdown-failed':
            raise IndependentRuntimeError('cleanup-unconfirmed')
        if (f['fault'] == 'return-timeout' and self.return_since is not None and
                self.lobby and not self.lobby.available and
                all(not item['active'] for item in self.seats.values())):
            # The last dormant guest would otherwise be released and polled
            # against an empty map, masking the real end as authority loss.
            raise ReturnExpired
        if f['fault']:
            self.problem = f"{f['label']} disconnected ({f['fault']}). No replacement requested."
        # No role, alive/dead flag, private conversation or current target on the host dashboard.
        state = f['status']
        if state in ('ghost', 'playing'):
            state = 'in match'
        if f['closed']:
            state = 'disconnected'
        self.seats[slot] = dict(label=f['label'], state=state, active=f['owned'], ready=f['ready_requested'],
                                phase=f['phase'], generation=f['generation'], occupied=f['occupied'],
                                capacity=f['capacity'], closed=f['closed'], round=f['round'])
        stalled = not f['closed'] and f['status'] in ('awaiting-view', 'roster-mismatch', 'host-unavailable', 'synchronizing')
        if stalled:
            self.missing_since.setdefault(slot, monotonic())
            delay = monotonic() - self.missing_since[slot]
            if delay > 9 and slot not in self.warned:
                self.warned.add(slot)
                self.problem = f"{f['label']} is waiting for a current Local observation."
            if delay > 15 and f['status'] in ('roster-mismatch', 'host-unavailable'):
                raise IndependentRuntimeError('roster-unconfirmed')
        else:
            self.missing_since.pop(slot, None)
            self.warned.discard(slot)

    async def poll_room(self):
        self.lobby = await self.session.lobby()
        self.last_lobby = monotonic()
        if self.lobby.authority == 'closed':
            raise RoomClosed
        if self.lobby.authority == 'lost':
            raise IndependentRuntimeError('lost-local-authority')

    async def release(self, slot, *, disconnected=False):
        self.language.lobby.retire(slot)
        if slot in self.players:
            self.players.pop(slot).retire()
        if disconnected:
            # Stop the completed runtime instance and free only its own
            # reservation. Never create another actor on a lost connection.
            if not await self.session.stop_actor(slot):
                raise IndependentRuntimeError('cleanup-unconfirmed')
            self.owned.pop(slot)
            self.event(slot, 'disconnected-drained')
            self.notice = f"{self.seats[slot]['label']} disconnected. Choose Add AI to use an open seat."
        else:
            self.event(slot, 'manual-remove')
            if not await self.remove(slot):
                raise IndependentRuntimeError('cleanup-unconfirmed')
        self.seats.pop(slot, None)
        self.halts.discard(slot)
        self.warned.discard(slot)
        self.missing_since.pop(slot, None)
        await self.poll_room()

    def status(self, force=False):
        if not force and monotonic() - self.last_publish < .33:
            return
        self.last_publish = monotonic()
        room = self.lobby
        lobby = bool(room and room.available)
        active = sum(x['active'] for x in self.seats.values())
        if lobby or not self.seats:
            self.return_since = None
        elif self.return_since is None and any(
                x['state'] in ('ended', 'waiting-host') for x in self.seats.values()):
            self.return_since = monotonic()
        phase = 'lobby' if lobby else next((x['phase'] for x in self.seats.values() if not x['closed']), 'waiting')
        valid = next((x for x in self.seats.values() if x['active']), {})
        live = dict(stage='running' if self.running else 'paused', phase=phase, lobby=lobby,
            compatible=True, capacity=room.capacity if lobby else valid.get('capacity', 0),
            occupied=room.occupied if lobby else valid.get('occupied', 0), free=room.addable if lobby else 0,
            active=active, pending=max(0, len(self.owned)-active-sum(x['closed'] for x in self.seats.values())),
            batch=self.batch, slots={slot: dict(v) for slot, v in self.seats.items()}, notice=self.notice,
            problem=self.problem, role_warnings=len(self.halts), model=self.language.status(), pace=self.language.pace,
            controls=dict(self.language.controls(), can_save=self.voices is not None,
                          saved=bool(self.saved and not self.stale_voices and self.saved.get('choices') == self.language.choices()),
                          stale=self.stale_voices),
            return_since=self.return_since,
            debrief=self.log.debrief() if lobby and hasattr(self.log, 'debrief') else ())
        self.publish(live)

    async def run_state(self, enabled):
        if not enabled:
            self.language.revoke()
            for p in self.players.values():
                p.retire(pause=True)
        if await self.session.match_run(enabled) is not enabled:
            raise IndependentRuntimeError('pause-unconfirmed')
        self.running = enabled
        if enabled and self.lobby and self.lobby.available:
            self.language.warm()
        self.notice = 'Players running.' if enabled else 'Paused. Only connection maintenance continues.'
        self.event('controller', 'run' if enabled else 'paused')

    async def configure(self, op, args, interrupted):
        before = self.language
        if (self.running or self.batch or not self.lobby or not self.lobby.available or
                interrupted() or any(not (x['active'] or x['closed']) for x in self.seats.values())):
            self.problem = 'Wait for a paused, stable lobby.'
            return
        choices = before.choices() if before.name and before.options else {}
        name = before.name or 'off'
        if op == 'remember':
            value = preset(choices, before.installed) if choices and self.voices else None
            if not value or not await asyncio.to_thread(self.voices.save, value):
                self.problem = 'Could not save these voices.'
                return
            self.saved = value
            self.stale_voices = False
            self.notice = 'Saved both voices for the next launch.'
            return
        if op == 'voice':
            if (not choices or len(args) != 2 or args[0] not in choices or
                    args[1] not in tuple(map(str, range(len(before.options))))):
                self.problem = 'Select an installed voice.'
                return
            choices[args[0]] = before.options[int(args[1])]
        else:
            name = args[0]
            if name == 'off' or self.voices is None:
                choices = {}
        # Keep the menu order fixed for this session. A changed tag cannot
        # be substituted between the displayed choice and the next inference.
        installed = before.installed
        embedded = getattr(getattr(before, 'orbit', None), 'engine', None) is not None
        if ((embedded and name not in ('off', BUILTIN)) or (not embedded and name == BUILTIN)):
            self.problem = 'End this session to change engines.'
            return
        if not installed and name != 'off' and not embedded:
            installed = await asyncio.to_thread(inventory)
        if name != 'off' and not choices and self.voices:
            choices = restored(self.saved, installed)
        if (not embedded and name != 'off' and not any(tag in installed and name in (tag, 'hybrid') for tag in MODELS[:2])):
            self.problem = 'Local model unavailable.'
            return
        if interrupted():
            return
        before.revoke()
        if not await asyncio.to_thread(before.close):
            raise IndependentRuntimeError('model-stop-unconfirmed')
        self.log.model_checkpoint(before.status(), reset=True)
        self.language = LanguageDesk(name, installed=installed, memory=before.cache.memory,
                                     continuing=before.name == name, orbit=getattr(before,'orbit',None), **choices)
        self.language.pace = before.pace
        for player in self.players.values():
            player.language = self.language
            if getattr(player, 'debate', None):
                player.debate.language = self.language
        self.stale_voices = False
        self.log.record('operator', event='model-changed', strategy=self.language.name or 'off',
                        **self.language.choices())
        self.notice = ('Using ' + self.language.name if self.language.name else 'Using local decisions.')

    async def manual(self, op, args, interrupted):
        await self.poll_room()
        if op != 'status':
            self.problem = ''
        if op in ('pause', 'resume', 'start') and not args:
            await self.run_state(op != 'pause')
        elif op == 'seats' and args in (['10'], ['15']):
            target = int(args[0])
            room = self.lobby
            if (self.running or self.owned or self.seats or self.batch or not room.available or
                    room.occupied != 1 or room.active or (room.capacity, target) not in ((10, 15), (15, 10))):
                self.problem = 'Change size only when paused and alone in a 10 or 15 seat lobby.'
            elif not interrupted():
                ok = await self.session.choose_lobby_seats(target)
                await self.poll_room()
                ok = ok and self.lobby.available and self.lobby.capacity == target
                self.log.record('operator', event='manual-seats', requested=target, confirmed=ok)
                if ok:
                    self.notice = f'Host confirmed {target} seats. Add guests separately.'
                else:
                    self.problem = 'Room size unconfirmed. Check the lobby total before adding guests.'
        elif op == 'pace' and len(args) == 1 and args[0] in PACING:
            self.language.pace = args[0]
            self.notice = 'Meeting chat: ' + args[0]
            self.log.record('operator', event='meeting-pace', setting=args[0])
        elif op in ('add', 'add-run') and len(args) == 1 and args[0].isascii() and args[0].isdecimal():
            requested = int(args[0])
            if not self.lobby.available:
                self.problem = 'Wait for a compatible private Local lobby.'
            elif not 1 <= requested <= 14:
                self.problem = 'Choose 1 to 14 guests.'
            elif self.lobby.addable == 0:
                self.problem = 'No open seats confirmed by the host. Check the actual lobby capacity.'
            elif op == 'add-run' and requested > self.lobby.addable:
                self.problem = 'Seats changed. Check the room and choose a new count.'
            else:
                if op == 'add-run' and not self.running and not interrupted():
                    await self.run_state(True)
                self.batch = requested
                noun = 'guest' if requested == 1 else 'guests'
                self.notice = f'Connecting up to {requested} {noun}. Checking each seat.'
                self.status(True)
                self.log.record('operator', event='manual-add', requested=requested, free=self.lobby.addable)
                confirmed = await self.add(requested, interrupted)
                self.batch = 0
                self.notice = f'Host confirmed {confirmed} of {requested} {noun}.'
                if confirmed != requested and not self.problem:
                    self.problem = 'Addition stopped. Check pending connections and available seats.'
                self.log.record('operator', event='batch-complete', requested=requested, confirmed=confirmed)
        elif op == 'remove' and len(args) == 1:
            name = args[0].lower()
            selected = [k for k, v in self.seats.items() if name in ('all', k, v['label'].lower())]
            if not selected or not self.lobby.available:
                self.problem = 'Select an AI guest in the private lobby.'
            else:
                removed = 0
                for slot in selected:
                    if interrupted() or not self.lobby.available:
                        break
                    await self.release(slot)
                    removed += 1
                    self.notice = f'Removed {removed} of {len(selected)} selected guests.'
                    self.status(True)
                if removed != len(selected):
                    self.problem = 'Removal interrupted. Check the roster before continuing.'
        elif (op == 'language' and len(args) == 1 and args[0] in (*MODELS, BUILTIN, 'off') or
              op == 'voice' or op == 'remember' and not args):
            await self.configure(op, args, interrupted)
        elif op != 'status':
            self.problem = 'Unknown command.'
        await self.poll_room()
        self.status(True)

    async def turn(self, interrupted):
        if not self.session.runtime_started:
            raise IndependentRuntimeError('runtime-unavailable')
        now = monotonic()
        if (self.last_turn and self.running and self.lobby and not self.lobby.available and
                self.gaps < 8 and now - self.last_turn >= 1.):
            self.gaps += 1
            self.log.record('controller', event='update-gap', duration_ms=round(1000*(now-self.last_turn)))
        self.last_turn = now
        if monotonic() - self.last_lobby >= .45:
            await self.poll_room()
        self.language.pump()
        for slot in self.owned:
            if slot not in self.rotation:
                self.rotation.append(slot)
        slice_start = monotonic()
        for _ in range(len(self.rotation)):
            if len(self.owned)>=10 and monotonic()-slice_start>=.045:
                break
            if interrupted():
                break
            slot = self.rotation.popleft()
            if slot not in self.owned:
                continue
            if self.seats.get(slot, {}).get('closed'):
                await self.release(slot, disconnected=True)
                continue
            f = await self.session.match_view(slot)
            if f['fault'] == 'transport-RemoteDisconnected' and slot not in self.link_losses:
                # A local Leave may already have closed the whole room,
                # before any one guest finishes its departure handshake.
                await self.poll_room()
            self.capture(f)
            if f['closed']:
                await self.release(slot, disconnected=True)
                continue
            self.rotation.append(slot)
            if slot not in self.players:
                self.players[slot] = Player(slot, self.language)
            p = self.players[slot]
            if not self.running:
                p.idle(f)
                continue
            d = p.step(f)
            if getattr(self.log, 'orbit', None):
                self.log.orbit.observe(f,p)
            if f['phase'] == 'lobby':
                await self.lobby_voice(f, interrupted)
            elif self.language.lobby.scene:
                self.language.lobby.reset()
            if p.warning:
                if slot not in self.halts:
                    self.event(slot, 'unsupported-personal-state')
                self.halts.add(slot)
                continue
            self.halts.discard(slot)
            self.log.counts(p, f['round'])
            if d and interrupted():
                p.queued(d, 0)
                break
            if d:
                outcome, action = await self.session.match_input(f, d.kind, d.target, d.number, d.text)
                p.queued(d, action)
                if getattr(self.log, 'orbit', None) and outcome=='queued':
                    self.log.orbit.observe(f,p,(d,action))
                if d.kind in ROLE_TEXT and p.debate:
                    self.log.record(slot, event='ability-speech', round=f['round'], meeting=p.meetings,
                                    action=action, outcome=outcome, source=p.debate.source)
                if d.kind == 'chat' and p.debate:
                    # Count the type of contribution without retaining messages,
                    # identities, private tells or alignment in the operator log.
                    topic = p.debate.topic
                    category = ('answer' if topic.startswith('answer') else
                                'report' if topic.startswith('report') else
                                'reasoning' if topic.startswith(('weigh', 'explain', 'check')) else
                                'reaction' if topic in ('interject', 'defend', 'support', 'join case',
                                                       'follow up', 'ask for proof', 'challenge', 'deflect') else
                                'question' if topic.startswith(('ask', 'invite', 'challenge')) else 'account')
                    self.log.record(slot, event='discussion', round=f['round'], meeting=p.meetings,
                                    action=action, category=category, outcome=outcome, source=p.debate.source)
                if d.kind == 'vote' and p.debate:
                    self.log.record(slot, event='ballot', round=f['round'], meeting=p.meetings,
                                    action=action, outcome=outcome, source=p.debate.source)
                if d.kind in ROUTES:
                    self.log.record(slot, event='destination', kind=d.kind, round=f['round'], action=action,
                                    outcome=outcome, **(p.route_receipt or dict(source='tactical')))
                if outcome != 'queued':
                    self.log.record(slot, event='admission', kind=d.kind, outcome=outcome, round=f['round'])
        self.status()
        self.log.save(self.language.status())


class Operator:
    """One producer at the UI and one serialized IPC owner. Stop always has priority."""
    def __init__(self, build, pid, run_id, out, language='hybrid', seconds=1800, limit=14, *, dotnet_path=None, engine=None, crew_config=None):
        self.build = build.resolve(strict=True)
        self.identity = inspect_build(self.build)
        self.out = out
        self.seconds = seconds
        self.model = language
        self.engine, self.crew_config = engine, crew_config
        dotnet = dotnet_path or shutil.which('dotnet')
        if not dotnet:
            raise ValueError('Install the .NET 8 runtime')
        self.config = IndependentRuntimeConfig(Path(dotnet), self.build / RUNTIME,
            run_id, '127.0.0.1', 22023, (), limit, True, True, request_timeout=12,
            shutdown_timeout=16, private_host_pid=pid, private_match=True)
        self.config.validate()
        self.commands = Queue(maxsize=1)
        self.executing = Event()
        self.stop = Event()
        self.stop_reason = 'manual-stop'
        self.memory = self.voices = None
        self.interrupt = Event()
        self.current = dict(stage='connecting', notice='Checking the private Local lobby.')
        self.done = Event()

    def submit(self, command):
        parts = command.lower().strip().split()
        if not parts:
            return False
        if parts[0] in ('stop', 'quit', 'exit'):
            self.stop.set()
            return True
        if parts[0] == 'pause':
            self.interrupt.set()
            return True
        if self.commands.full() or self.stop.is_set() or len(command) > 100:
            return False
        self.commands.put_nowait(parts)
        return True

    def publish(self, value):
        self.current = value

    def host_stop(self, cause):
        if not self.stop.is_set():
            self.stop_reason = cause if cause in ('resource-limit', 'time-limit', 'game-exit', 'hard-limit',
                                                   'lifetime-error') else 'host-closed'
            self.stop.set()

    def work(self):
        try:
            asyncio.run(self._operate())
        except Exception as error:
            self.publish(dict(stage='failed', problem='Controller could not finish. ' + type(error).__name__,
                              notice='Check the local session record before starting again.'))
        finally:
            self.done.set()

    async def _operate(self):
        journal = Journal(self.out, self.identity)
        session = IndependentRuntimeSession(self.config)
        language = None
        crew = None
        deadline = monotonic() + self.seconds
        error = ''
        cause = 'manual-stop'
        def interrupted():
            return self.stop.is_set() or self.interrupt.is_set() or monotonic() >= deadline
        try:
            await session.start()
            installed = await asyncio.to_thread(inventory) if self.model not in ('off', BUILTIN) else {}
            saved = await asyncio.to_thread(self.voices.read) if self.voices and installed else None
            journal.orbit = Orbit(installed, engine=self.engine, crew_config=self.crew_config)
            language = LanguageDesk(self.model, installed=installed, memory=self.memory, orbit=journal.orbit, **restored(saved, installed))
            crew = LiveCrew(session, journal, language, self.publish, voices=self.voices, saved=saved)
            journal.record('operator', event='model-selected', strategy=language.name or 'off', **language.choices())
            journal.event('controller', 'compatible')
            while not self.stop.is_set() and monotonic() < deadline:
                if self.interrupt.is_set():
                    self.interrupt.clear()
                    if not self.commands.empty():
                        self.commands.get_nowait()
                    await crew.manual('pause', [], interrupted)
                if not self.commands.empty():
                    self.executing.set()
                    try:
                        op, *args = self.commands.get_nowait()
                        await crew.manual(op, args, interrupted)
                    finally:
                        self.executing.clear()
                if not interrupted():
                    await crew.turn(interrupted)
                # Limit catch-up bursts and keep the round-robin moving at high occupancy.
                await asyncio.sleep((.012 if len(crew.owned)>=10 else .032)
                                    if crew.running and crew.owned else .09)
            if monotonic() >= deadline:
                journal.event('controller', 'deadline')
                cause = 'deadline'
            elif self.stop_reason != 'manual-stop':
                cause = self.stop_reason
                journal.event('controller', cause)
        except RoomClosed:
            cause = 'host-closed'
            journal.event('controller', cause)
        except ReturnExpired:
            cause = 'return-timeout'
            journal.event('controller', cause)
        except Exception as ex:
            cause = 'fault'
            error = str(ex) if isinstance(ex, IndependentRuntimeError) else type(ex).__name__
            import traceback
            where = traceback.extract_tb(ex.__traceback__)[-1]
            journal.record('controller', event='failure', reason=error,
                           module=Path(where.filename).name, line=where.lineno)
        finally:
            self.stop.set()
            self.publish(dict(stage='stopping', notice='Draining guests and closing the local model worker.'))
            if crew:
                language = crew.language
                for p in crew.players.values():
                    p.retire()
            if language:
                language.revoke()
            cleanup = await session.close()
            model_exit = (await asyncio.to_thread(language.close)) if language else True
            if language:
                journal.save(language.status(), True)
            report = dict(source_drain=cleanup.source_drain_confirmed, exited=cleanup.process_exited,
                streams=cleanup.streams_completed, forced=cleanup.forced_termination, returncode=cleanup.returncode,
                model_stopped=bool(model_exit), stop_reason=cause, failure=error or session.failure or '')
            if journal.orbit and cleanup.process_exited and cleanup.source_drain_confirmed:
                try:
                    await asyncio.to_thread(journal.orbit.finish, self.out)
                except (ValueError, OSError, TypeError):
                    journal.event('controller','debrief-write-failed')
            journal.finish(report)
            success = (report['source_drain'] and report['exited'] and report['streams'] and
                       not report['forced'] and report['model_stopped'] and not report['failure'])
            detail = report['failure'] or 'Stop could not be verified.'
            reason = {'deadline': 'Session time reached. ', 'host-closed': 'Local room closed. ',
                      'resource-limit': 'Low memory or disk space. ', 'time-limit': 'Session time reached. ',
                      'return-timeout': 'Play Again window expired. '}.get(cause, '')
            self.publish(dict(stage='stopped' if success else 'failed', stop_reason=cause,
                notice=reason + ('All guests and local workers stopped.' if success else 'Check the saved cleanup record.'),
                problem='' if success else detail, folder=str(self.out)))
