"""Opt-in, offline scheduling policy; no workers, model calls or gameplay inputs.

A future adapter must validate participant metadata, supply only admitted actor
memory, execute leases with per-call settings, and revalidate gameplay authority.
This module deliberately does not adapt Session/AsyncProposal or mutate MODEL.
"""
from __future__ import annotations

from collections import deque
from dataclasses import dataclass
import math

TIERS = ('quality', 'balanced', 'speed')
APPROVED_REASONING_MODEL = 'qwen3:4b'
OPTIONAL_VISION_MODEL = 'qwen3-vl:2b-instruct'


def _int(value, name, minimum=1):
    if type(value) is not int or value < minimum:
        raise ValueError(f'{name} must be an integer >= {minimum}')


def _seconds(value, name, minimum=0.):
    if type(value) not in (int, float) or not math.isfinite(value) or value < minimum:
        raise ValueError(f'{name} must be finite and >= {minimum}')


def _text(value, name):
    if type(value) is not str or not value.strip() or len(value) > 160:
        raise ValueError(f'{name} must be nonempty bounded text')


@dataclass(frozen=True)
class Limits:
    enabled: bool = False
    balanced_from: int = 10
    speed_from: int = 20
    population_hysteresis: int = 2
    cooldown_seconds: float = 30.
    queue_pressure_seconds: float = 2.
    latency_pressure_seconds: float = 4.
    memory_pressure_fraction: float = .8
    max_actors: int = 256  # Resource setting, never an EHR participant limit.
    max_queued: int = 128
    max_queued_per_actor: int = 2
    max_inflight: int = 1
    max_request_bytes: int = 65536
    max_actor_bytes: int = 262144
    max_total_bytes: int = 8388608
    max_result_bytes: int = 65536
    max_model_mib: int = 8192
    max_request_seconds: float = 30.
    max_inference_seconds: float = 10.

    def __post_init__(self):
        if type(self.enabled) is not bool:
            raise ValueError('enabled must be boolean')
        for name in ('balanced_from', 'speed_from', 'max_actors', 'max_queued',
                     'max_queued_per_actor', 'max_inflight', 'max_request_bytes',
                     'max_actor_bytes', 'max_total_bytes', 'max_result_bytes', 'max_model_mib'):
            _int(getattr(self, name), name)
        _int(self.population_hysteresis, 'population_hysteresis', 0)
        if not 1 < self.balanced_from < self.speed_from:
            raise ValueError('population boundaries must increase above one')
        if self.population_hysteresis >= min(self.balanced_from, self.speed_from - self.balanced_from):
            raise ValueError('population hysteresis must fit the tier boundaries')
        for name in ('cooldown_seconds', 'queue_pressure_seconds', 'latency_pressure_seconds',
                     'max_request_seconds', 'max_inference_seconds'):
            _seconds(getattr(self, name), name)
        _seconds(self.memory_pressure_fraction, 'memory_pressure_fraction')
        if not 0 < self.memory_pressure_fraction <= 1:
            raise ValueError('memory_pressure_fraction must be in (0, 1]')
        if min(self.queue_pressure_seconds, self.latency_pressure_seconds,
               self.max_request_seconds, self.max_inference_seconds) <= 0:
            raise ValueError('pressure and deadline budgets must be positive')


@dataclass(frozen=True)
class ModelProfile:
    name: str
    tier: str
    memory_mib: int | None = None  # Conservative per-lease weights + KV/workspace estimate.
    approved: bool = False
    purpose: str = 'reasoning'
    context_tokens: int = 2048
    output_tokens: int = 48

    def __post_init__(self):
        _text(self.name, 'model name')
        if self.tier not in TIERS or self.purpose not in ('reasoning', 'vision'):
            raise ValueError('invalid model tier or purpose')
        if type(self.approved) is not bool:
            raise ValueError('approved must be boolean')
        if self.memory_mib is not None:
            _int(self.memory_mib, 'memory_mib')
        _int(self.context_tokens, 'context_tokens')
        _int(self.output_tokens, 'output_tokens')
        if self.output_tokens > self.context_tokens:
            raise ValueError('output tokens exceed context tokens')


@dataclass(frozen=True)
class Scope:
    session: str
    round: str
    actor: str

    def __post_init__(self):
        for name in ('session', 'round', 'actor'):
            _text(getattr(self, name), name)


@dataclass(frozen=True, eq=False)
class ActorHandle:
    scope: Scope
    generation: int


@dataclass(frozen=True)
class ActorMemory:
    owner: ActorHandle
    data: bytes


@dataclass(frozen=True, eq=False)
class Ticket:
    owner: ActorHandle
    sequence: int
    deadline: float


@dataclass(frozen=True)
class Admission:
    status: str
    ticket: Ticket | None = None


@dataclass(frozen=True)
class Selection:
    requested_tier: str
    profile: ModelProfile | None
    status: str
    speedup_verified: bool = False


@dataclass(frozen=True, eq=False)
class Lease:
    ticket: Ticket
    profile: ModelProfile
    memory: ActorMemory
    deadline: float
    timeout_seconds: float


@dataclass(frozen=True)
class Completion:
    status: str
    owner: ActorHandle | None = None
    sequence: int | None = None
    data: bytes | None = None


@dataclass
class _Queued:
    ticket: Ticket
    memory: ActorMemory
    submitted: float


@dataclass
class _Running:
    lease: Lease
    started: float
    retired: str | None = None


class SharedModelScheduler:
    """Single-owner event-loop policy; callers serialize all method invocations.

    Handles/tickets/leases use identity, so copied tokens cannot replay work.
    Cancellation never implies a running inference has stopped. Its slot and
    actor/context memory remain reserved until complete() acknowledges return.
    """
    def __init__(self, *, limits=None, profiles=None, installed_models=()):
        self.limits = limits if limits is not None else Limits()
        if type(self.limits) is not Limits:
            raise ValueError('limits must be Limits')
        self.profiles = tuple(profiles) if profiles is not None else (
            ModelProfile(APPROVED_REASONING_MODEL, 'quality', approved=True),)
        if any(type(p) is not ModelProfile for p in self.profiles):
            raise ValueError('profiles must be ModelProfile instances')
        if len({p.name for p in self.profiles}) != len(self.profiles):
            raise ValueError('model names must be unique')
        self.installed_models = frozenset(installed_models)
        for name in self.installed_models:
            _text(name, 'installed model')
        self._actors = {}
        self._watermarks = {}
        self._queues = {}
        self._turns = deque()
        self._running = {}
        self._generation = 0
        self._now = None
        self._tier = None
        self._tier_changed = None
        self._active_model = None
        self._model_changed = None
        self._latency = None

    def _time(self, now):
        _seconds(now, 'now')
        if self._now is not None and now < self._now:
            raise ValueError('now must be monotonic')
        self._now = now

    def _current(self, owner):
        return (type(owner) is ActorHandle and type(owner.scope) is Scope
                and self._actors.get(owner.scope.actor) is owner)

    @property
    def population(self):
        return len(self._actors)

    @property
    def queued(self):
        return sum(len(q) for q in self._queues.values())

    @property
    def inflight(self):
        return len(self._running)

    @property
    def reserved_model_mib(self):
        return sum(run.lease.profile.memory_mib for run in self._running.values())

    def _memories(self):
        for queue in self._queues.values():
            for job in queue:
                yield job.memory
        for run in self._running.values():
            yield run.lease.memory

    def reserved_bytes(self, actor=None):
        return sum(len(memory.data) for memory in self._memories()
                   if actor is None or memory.owner.scope.actor == actor)

    def register(self, scope):
        """Explicitly replace actor lifecycle ownership; never infer metadata."""
        if type(scope) is not Scope:
            raise ValueError('scope must be Scope')
        if not self.limits.enabled:
            raise RuntimeError('scheduler disabled')
        previous = self._actors.get(scope.actor)
        if previous is None and len(self._actors) >= self.limits.max_actors:
            raise ValueError('actor resource capacity reached')
        if previous is not None:
            self.invalidate(previous)
        self._generation += 1
        owner = ActorHandle(scope, self._generation)
        self._actors[scope.actor] = owner
        self._watermarks[owner] = -1
        return owner

    def _drop_queue(self, owner):
        self._queues.pop(owner, None)
        self._turns = deque(turn for turn in self._turns if turn is not owner)

    def invalidate(self, owner):
        if not self._current(owner):
            return False
        self._drop_queue(owner)
        for run in self._running.values():
            if run.lease.ticket.owner is owner:
                run.retired = 'stale-owner'
        del self._actors[owner.scope.actor]
        self._watermarks.pop(owner, None)
        return True

    def expire(self, now):
        self._time(now)
        expired = 0
        for owner, queue in tuple(self._queues.items()):
            fresh = deque(job for job in queue if job.ticket.deadline > now)
            expired += len(queue) - len(fresh)
            if fresh:
                self._queues[owner] = fresh
            else:
                self._drop_queue(owner)
        for run in self._running.values():
            if now >= run.lease.deadline and run.retired is None:
                run.retired = 'expired'
                expired += 1
        return expired

    def submit(self, owner, sequence, memory, *, deadline, now, kind='reasoning'):
        self.expire(now)
        _int(sequence, 'sequence', 0)
        _seconds(deadline, 'deadline')
        if not self.limits.enabled:
            return Admission('disabled')
        # Deterministic inputs stay with the existing authority-checked controller.
        if kind != 'reasoning':
            return Admission('outside-model-scheduler')
        if not self._current(owner):
            return Admission('stale-owner')
        if type(memory) is not ActorMemory or memory.owner is not owner or type(memory.data) is not bytes:
            return Admission('memory-owner-mismatch')
        if deadline <= now:
            return Admission('expired')
        if sequence <= self._watermarks[owner]:
            return Admission('replayed-sequence')
        if self.queued >= self.limits.max_queued:
            return Admission('queue-full')
        if len(self._queues.get(owner, ())) >= self.limits.max_queued_per_actor:
            return Admission('actor-queue-full')
        size = len(memory.data)
        if (size > self.limits.max_request_bytes
                or self.reserved_bytes(owner.scope.actor) + size > self.limits.max_actor_bytes
                or self.reserved_bytes() + size > self.limits.max_total_bytes):
            return Admission('context-memory-budget')
        ticket = Ticket(owner, sequence, min(deadline, now + self.limits.max_request_seconds))
        if owner not in self._queues:
            self._queues[owner] = deque()
            self._turns.append(owner)
        self._queues[owner].append(_Queued(ticket, memory, now))
        self._watermarks[owner] = sequence
        return Admission('queued', ticket)

    def cancel(self, ticket):
        if type(ticket) is not Ticket:
            return False
        for owner, queue in tuple(self._queues.items()):
            fresh = deque(job for job in queue if job.ticket is not ticket)
            if len(fresh) != len(queue):
                if fresh:
                    self._queues[owner] = fresh
                else:
                    self._drop_queue(owner)
                return True
        for run in self._running.values():
            if run.lease.ticket is ticket:
                if run.retired is not None:
                    return False
                run.retired = 'cancelled'
                return True
        return False

    def selection(self, now):
        self.expire(now)
        limits = self.limits
        population = self.population
        target = 2 if population >= limits.speed_from else 1 if population >= limits.balanced_from else 0
        oldest = max((now - job.submitted for queue in self._queues.values() for job in queue), default=0.)
        memory_pressure = (self.reserved_model_mib >= limits.max_model_mib * limits.memory_pressure_fraction
                           or self.reserved_bytes() >= limits.max_total_bytes * limits.memory_pressure_fraction)
        pressure = oldest >= limits.queue_pressure_seconds or memory_pressure or (
            self._latency is not None and self._latency >= limits.latency_pressure_seconds)
        if pressure:
            target = min(2, target + 1)
        if self._tier is None:
            self._tier, self._tier_changed = target, now
        elif target != self._tier:
            recovery_boundary = (limits.balanced_from if self._tier == 1 else limits.speed_from)
            recovering = target < self._tier
            if (now - self._tier_changed >= limits.cooldown_seconds
                    and (not recovering or population <= recovery_boundary - limits.population_hysteresis)):
                self._tier, self._tier_changed = target, now
        tier = TIERS[self._tier]
        if not limits.enabled:
            return Selection(tier, None, 'disabled')
        available = [p for p in self.profiles if p.approved and p.name in self.installed_models
                     and p.purpose == 'reasoning'
                     and not p.name.strip().rsplit('/', 1)[-1].lower().startswith('qwen3-vl')
                     and p.memory_mib is not None and p.memory_mib <= limits.max_model_mib]
        if not available:
            return Selection(tier, None, 'unavailable:approved-installed-reasoning-memory-budget')
        # Prefer requested tier; fall back explicitly, without inventing a speedup.
        chosen = min(available, key=lambda p: (abs(TIERS.index(p.tier) - self._tier), TIERS.index(p.tier), p.name))
        status = 'ready' if chosen.tier == tier else 'fallback:requested-tier-unavailable'
        if self._active_model is not None and chosen != self._active_model:
            if self.inflight:
                return Selection(tier, None, 'draining:previous-model-inflight')
            if self._active_model in available and now - self._model_changed < limits.cooldown_seconds:
                return Selection(tier, self._active_model, 'held:model-switch-cooldown')
        return Selection(tier, chosen, status)

    def dispatch(self, now):
        """Return one work lease, never execute it or wait for a model."""
        selection = self.selection(now)
        if (selection.profile is None or self.inflight >= self.limits.max_inflight
                or self.reserved_model_mib + selection.profile.memory_mib > self.limits.max_model_mib):
            return None
        busy = {run.lease.ticket.owner.scope.actor for run in self._running.values()}
        for _ in range(len(self._turns)):
            owner = self._turns.popleft()
            if owner.scope.actor in busy:
                self._turns.append(owner)
                continue
            queue = self._queues[owner]
            job = queue.popleft()
            if queue:
                self._turns.append(owner)
            else:
                del self._queues[owner]
            profile = selection.profile
            if profile != self._active_model:
                self._active_model, self._model_changed = profile, now
            timeout = min(self.limits.max_inference_seconds, job.ticket.deadline - now)
            lease = Lease(job.ticket, profile, job.memory, now + timeout, timeout)
            self._running[lease] = _Running(lease, now)
            return lease
        return None

    def complete(self, lease, data, *, now):
        """Acknowledge a returned worker; release resources, reject stale output.

        The returned bytes are only a proposal. Existing scope, observation and
        allowed-choice validation remains mandatory before any gameplay input.
        """
        self.expire(now)
        run = self._running.pop(lease, None) if type(lease) is Lease else None
        if run is None:
            return Completion('unknown-or-replayed-lease')
        if run.retired is not None:
            return Completion(run.retired)
        if not self._current(lease.ticket.owner):
            return Completion('stale-owner')
        if type(data) is not bytes or len(data) > self.limits.max_result_bytes:
            return Completion('invalid-result')
        elapsed = now - run.started
        self._latency = elapsed if self._latency is None else .25 * elapsed + .75 * self._latency
        return Completion('accepted', lease.ticket.owner, lease.ticket.sequence, data)
