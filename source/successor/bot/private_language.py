"""Personal decisions using pinned local models. No shared conversation or player state."""
from __future__ import annotations

from dataclasses import dataclass
import time

from shared_model_runtime import SharedModelRuntime
from shared_model_scheduler import Limits, ModelProfile
from private_destinations import DestinationDesk
from private_decisions import DecisionDesk, MEETING_SECONDS
from private_lobby import LobbyDesk

from private_models import (BUILTIN, FAST, WRITER, INSTRUCT, INSTRUCT_DIGEST, MODELS, LFM_NAMES, MIXED,
                            Channel, Warmup, inventory, local_models, voice_options)

PACING = {'calm': 2.8, 'social': 1.95, 'lively': 1.42}


@dataclass(frozen=True)
class Audience:
    run: str
    slot: str
    owner: str
    generation: int
    round: int
    life: int
    player: int
    listeners: tuple[tuple[int, int], ...]

    @classmethod
    def current(cls, frame, *, ballot=False):
        v = frame.get('view')
        if not v or v['dead'] or frame['paused'] or not frame['owned'] or frame['phase'] != 'meeting':
            return None
        m = v['meeting']
        if not m or m['seconds_left'] <= 1.2:
            return None
        phase = m.get('ballot_phase', 0)
        if (ballot and (phase == 1 or not m['can_vote'] or m['own_vote']) or
                not ballot and (phase == 2 or not m['can_speak'])):
            return None
        listeners = tuple(sorted((p['id'], p['color']) for p in m['players']
                                 if not p['dead'] and not p['disconnected']))
        if v['player'] not in {i for i, _ in listeners}:
            return None
        return cls(frame['run_id'], frame['slot'], frame['owner'], frame['generation'], frame['round'],
                   v['life'], v['player'], listeners)


class PromptCache:
    """Single-worker request budget. Never store a prompt, slot or player.

    This VM's local runner saved 8 GiB of previous prompt states, even with
    a 1280-token context. Occasionally request unload after this completion.
    This does not stop Ollama, delete weights or clear our actors' notebooks.
    """
    def __init__(self, memory=None, *, between_meetings=False):
        self.memory = memory
        self.between_meetings = between_meetings
        self.requests = self.size = self.releases = self.pressure = 0

    def __call__(self, model, size):
        self.requests += 1
        self.size += size
        reserve = min(self.memory()) if self.memory else 0
        low = self.memory is not None and reserve < 2560 << 20
        large = model not in (FAST, *LFM_NAMES)
        if (low or self.requests >= (32 if large else 64) or
                self.size >= (48000 if large else 84000)):
            self.pressure += int(low)
            self.releases += 1
            self.requests = self.size = 0
            return 0
        # Reuse the reviewed client settings. Memory and byte limits
        # above still request immediate release, even in a long meeting.
        return '10m' if self.between_meetings and large and reserve >= 3000 << 20 else '30s'


class LanguageDesk:
    """Only share model weights. Each request has one actor and its own prompt."""
    def __init__(self, name='', *, installed=(), executor=None, clock=time.monotonic, memory=None,
                 lobby_voice=None, meeting_voice=None, continuing=False, orbit=None):
        self.orbit = orbit
        self.clock = clock
        self.pace = 'lively'
        self.next_message = 0.
        self.warmup = None
        self.embedded = getattr(orbit, 'engine', None) is not None
        if name == BUILTIN and not self.embedded:
            raise ValueError('Built-in engine unavailable')
        if self.embedded and (installed or name not in (BUILTIN, 'off', '')):
            raise ValueError('Cannot mix local runners')
        self.live_inventory = not self.embedded and executor is None and type(installed) is dict
        # A missing model never triggers a pull. Hybrid can run with the one
        # model present. A specific choice never silently changes to another.
        present = [n for n in (FAST, WRITER) if n in installed and name in ('hybrid', n)]
        self.installed = installed
        self.options = voice_options(installed)
        if name == BUILTIN:
            present = [BUILTIN]
            self.options = (BUILTIN,)
        if memory and not continuing and present and present[0] == FAST and min(memory()) < 5500 << 20:
            present = [FAST]
            self.options = ()
        self.name = 'hybrid' if len(present) == 2 else (present or [''])[0]
        self.planner = present[0] if present else ''
        self.writer = present[-1] if present else ''
        approved = type(installed) is dict and installed.get(INSTRUCT) == INSTRUCT_DIGEST
        default_voice = (INSTRUCT if approved and self.planner == FAST else
                         self.options[0] if self.options else '')
        # Hybrid can reuse the selected, pinned 4B Instruct runner for the
        # expensive ballots. Do not load a second 4B model just for a vote.
        if len(present) == 2 and approved and (meeting_voice or default_voice) == INSTRUCT:
            self.writer = INSTRUCT
        self.cache = PromptCache(memory)
        self.writer_cache = PromptCache(memory) if len(present) == 2 else None
        self.workers = []

        self.budgets = {}
        runtimes = {}

        def check(model, remaining):
            # Recheck even if the local tag was replaced after opening Edit.
            # A missing, remote or re-pointed model gets no player context.
            if inventory(min(.75, remaining)).get(model) != installed[model]:
                raise ValueError('Local model changed')

        def start(model, budget=None):
            if model in runtimes:
                return runtimes[model]
            self.budgets[model] = budget = budget or PromptCache(memory)
            budget.between_meetings = self.live_inventory and model in (WRITER, meeting_voice or default_voice)
            profile = ModelProfile(model, 'quality', 1536 if model in (FAST, BUILTIN) else 4096, True,
                                   context_tokens=1280, output_tokens=72)
            # One shared CPU runner. A full room may leave the game in
            # the foreground throughout a turn. Only a public discussion
            # gets the longer lease. The game clock always wins.
            ceiling = MEETING_SECONDS if model in (INSTRUCT, WRITER, BUILTIN) else 9.5
            limits = Limits(enabled=True, max_actors=14, max_queued=14, max_queued_per_actor=1,
                            max_inflight=1, max_request_bytes=4096, max_actor_bytes=8192,
                            max_total_bytes=65536, max_result_bytes=384,
                            max_request_seconds=ceiling+.5, max_inference_seconds=ceiling)
            worker = SharedModelRuntime(limits=limits, profiles=[profile], installed_models=(model,),
                                        clock=clock, executor=executor, seat_router=orbit.route if orbit else None,
                                        inventory_check=check if self.live_inventory else None,
                                        keep_alive_policy=budget if executor is None else None)
            runtimes[model] = worker
            self.workers.append(worker)
            worker.start()
            return worker

        def channel(selected):
            if not self.writer or not self.options:
                return None
            mode = selected or default_voice
            if not mode:
                return None
            if mode not in self.options:
                raise ValueError('Unavailable local voice')
            if mode == MIXED:
                tags = self.options[0], next(t for t in LFM_NAMES if t in installed)
            else:
                tags = (mode,)
            return Channel(mode, tags, tuple(start(t) for t in tags))

        try:
            self.worker = start(self.planner, self.cache) if present else None
            self.voice = start(self.writer, self.writer_cache) if self.writer_cache else self.worker
            self.lobby_channel = channel(lobby_voice)
            self.meeting_channel = channel(meeting_voice)
        except BaseException:
            for worker in self.workers:
                worker.close(timeout=1.)
            raise
        self.routes = DestinationDesk(self.worker, clock, embedded=self.embedded)
        self.decisions = DecisionDesk(self.worker, clock, voice=self.voice, channel=self.meeting_channel,
                                      busy=self.busy, seconds=9.5 if self.writer != FAST or self.meeting_channel else 5.,
                                      instruct_votes=self.writer == INSTRUCT, memory=memory, embedded=self.embedded)
        self.lobby = LobbyDesk(self.lobby_channel.engines[0] if self.lobby_channel else None, clock,
                               channel=self.lobby_channel, busy=self.busy, seconds=9.5, embedded=self.embedded,
                               rematch_room=getattr(orbit, 'rematch_room', None),
                               rematch_counts=getattr(orbit, 'rematch_counts', None),
                               saved_round=getattr(orbit, 'saved_round', None))

    def warm(self):
        """Use early lobby time. Cold starts remain functional if this is skipped."""
        if (self.warmup or not self.live_inventory or not self.cache.memory or not self.meeting_channel or
                self.busy() or min(self.cache.memory()) < 6000 << 20):
            return
        # Only the large voice actually selected for the upcoming meeting.
        # Do not load an unused model when the host chose an alternative.
        tag = next((t for t in self.meeting_channel.tags if t not in (FAST, *LFM_NAMES)), None)
        if not tag:
            return
        self.warmup = Warmup(self.installed[tag], tag)
        self.warmup.start()

    def busy(self):
        return bool(self.warmup and self.warmup.thread.is_alive()) or any(w.snapshot().inflight for w in self.workers)

    def choices(self):
        return {'lobby_voice': self.lobby_channel.mode if self.lobby_channel else '',
                'meeting_voice': self.meeting_channel.mode if self.meeting_channel else ''}

    def controls(self):
        # Only the local controls need the inventory. Don't put a list of
        # unrelated models installed on this PC in the session receipts.
        mask = 17 if self.embedded else 1
        for index, tag in enumerate((FAST, WRITER), 1):
            if tag in self.installed:
                mask |= 1 << index
        if mask == 7:
            mask |= 8
        return dict(brain_mask=mask, options=self.options, **self.choices())

    def cancel(self, slot):
        self.decisions.cancel(slot)
        self.routes.cancel(slot)

    def revoke(self):
        if self.warmup:
            self.warmup.cancel()
        self.lobby.reset()
        self.decisions.revoke()
        self.routes.revoke()
        self.next_message = 0.

    def pump(self):
        self.decisions.pump(self.next_message)
        self.routes.pump(speech=bool(self.decisions.jobs or self.lobby.turn or
                                     any(w.snapshot().inflight for w in self.workers if w is not self.worker)))

    def status(self):
        stats = self.decisions.stats
        caches = self.budgets.values()
        return dict(model=self.name or 'local-rules', voice_model=self.choices()['meeting_voice'], ballot_model=self.planner,
                    **self.choices(),
                    close_vote_model=self.writer,
                    quiet_vote_model=self.writer if self.decisions.instruct_votes else self.planner,
                    route_model=self.planner, busy=self.busy(),
                      preload=self.warmup.result if self.warmup else 'none',
                      preload_ms=self.warmup.ms if self.warmup else 0,
                    cache_release_requests=sum(c.releases for c in caches),
                    low_memory_releases=sum(c.pressure for c in caches),
                    backoff=bool(self.worker and not self.decisions.enabled), queued=len(self.decisions.jobs),
                    requests=stats['speech_requested'], used=stats['spoken'], fallback=0,
                    expired=stats['expired'], retired=stats['invalidated'],
                    rejected=stats['rejected'], last_ms=stats['last_ms'],
                    replyTimes=dict(lobby=self.lobby.times.summary, route=self.routes.times.summary,
                                    **{k: v.summary for k, v in self.decisions.times.items()}),
                    **self.routes.status(), **self.decisions.status(), **self.lobby.status())

    def close(self):
        self.revoke()
        for worker in self.workers:
            worker.close(timeout=0.)
        deadline = time.monotonic() + MEETING_SECONDS + .5
        if self.warmup:
            self.warmup.thread.join(timeout=2.)
        drained = [w.close(timeout=max(0., deadline-time.monotonic())) for w in self.workers]
        return all(drained) and not (self.warmup and self.warmup.thread.is_alive())
