"""Explicit-start shared local inference, with bounded workers and owned leases.

No I/O occurs on import or construction. This is an inference adapter, never a
participant admission or gameplay authority. Existing Session validation remains
mandatory. A cancelled or timed-out call retains its slot until actual return.
"""
from __future__ import annotations

import copy
from dataclasses import dataclass
import json
import math
import threading
import time

import shared_model_scheduler as policy
import prompt_budget_diagnostics as budget_diagnostics


def _seconds(value):
    if type(value) not in (int, float) or not math.isfinite(value) or value < 0:
        raise ValueError('time must be finite and nonnegative')
    return value


class PromptBudgetExceeded(ValueError):
    """Only the exact serializer byte-limit branch authorizes view preflight."""

    def __init__(self, message, *, budget_bytes=None, observed_bytes=None):
        super().__init__(message)
        self.budget_bytes = budget_bytes
        self.observed_bytes = observed_bytes


def _encode(value, limit):
    """Serialize a fresh immutable snapshot without retaining a mutable prompt."""
    data = bytearray()
    for part in json.JSONEncoder(ensure_ascii=False, allow_nan=False,
                                 separators=(',', ':')).iterencode(value):
        # A codepoint needs at least one UTF-8 byte. This lower bound only
        # identifies a part that cannot fit; the normal exact byte check below
        # still handles multibyte text. JSONEncoder already allocated the text
        # part, but avoid allocating a second oversized copy as UTF-8 bytes.
        if len(part) > limit - len(data):
            size = 0
            for start in range(0, len(part), 4096):
                size += len(part[start:start + 4096].encode('utf-8'))
            # Scan the WHOLE part first. A late lone surrogate must retain its
            # UnicodeEncodeError precedence over the budget exception, which
            # alone authorizes goal-view preflight.
            raise PromptBudgetExceeded('serialized prompt/result exceeds byte budget',
                budget_bytes=limit, observed_bytes=len(data) + size)
        chunk = part.encode('utf-8')
        if len(data) + len(chunk) > limit:
            raise PromptBudgetExceeded('serialized prompt/result exceeds byte budget',
                budget_bytes=limit, observed_bytes=len(data) + len(chunk))
        data.extend(chunk)
    return bytes(data)


def prepare_prompt(messages, schema, *, temperature=0.6, max_output_tokens=None,
                   max_bytes=65536):
    """Prepare messages already admitted by the existing actor policy."""
    if (type(messages) is not list or not messages or type(schema) is not dict
            or any(type(m) is not dict or set(m) != {'role', 'content'}
                   or m['role'] not in ('system', 'user', 'assistant')
                   or type(m['content']) is not str for m in messages)
            or type(temperature) not in (int, float)
            or not math.isfinite(temperature) or not 0 <= temperature <= 2
            or (max_output_tokens is not None and
                (type(max_output_tokens) is not int or max_output_tokens < 1))
            or type(max_bytes) is not int or max_bytes < 1):
        raise ValueError('invalid structured prompt')
    try:
        data = _encode({'messages': messages, 'schema': schema,
                       'temperature': temperature, 'output_tokens': max_output_tokens}, max_bytes)
    except PromptBudgetExceeded as exc:
        budget_diagnostics.record(exc.budget_bytes, exc.observed_bytes, exceeded=True)
        raise
    budget_diagnostics.record(max_bytes, len(data), exceeded=False)
    return data


class OllamaLeaseExecutor:
    """Production adapter; uses only fixed loopback HTTP and exact lease settings."""
    def __init__(self, *, max_response_bytes=1048576, clock=time.monotonic,
                 check_pending=None, keep_alive_policy=None, seat_router=None):
        self._seat_router = seat_router
        if type(max_response_bytes) is not int or not 1 <= max_response_bytes <= 8388608:
            raise ValueError('response budget must be between 1 byte and 8 MiB')
        if not callable(clock):
            raise ValueError('clock must be callable')
        self.max_response_bytes = max_response_bytes
        self._clock = clock
        self._check_pending = check_pending
        self._keep_alive_policy = keep_alive_policy

    def __call__(self, lease, *, max_result_bytes, max_request_bytes):
        from ollama_client import call_structured_local
        prompt = json.loads(lease.memory.data.decode('utf-8'))
        if type(prompt) is not dict or set(prompt) != {'messages', 'schema', 'temperature', 'output_tokens'}:
            raise ValueError('invalid serialized prompt')
        # Validate even low-level submit callers before any network operation.
        prepare_prompt(prompt['messages'], prompt['schema'], temperature=prompt['temperature'],
                       max_output_tokens=prompt['output_tokens'], max_bytes=max_request_bytes)
        output_tokens = min(lease.profile.output_tokens,
                            prompt['output_tokens'] or lease.profile.output_tokens)
        model = lease.profile.name
        if self._seat_router:
            until = min(lease.deadline, self._clock()+lease.timeout_seconds)
            def remaining_time():
                remaining = min(self._check_pending(lease), until-self._clock())
                if remaining <= 0:
                    raise RuntimeError('expired model request')
                return remaining
            route = self._seat_router(lease, prompt['messages'], prompt['schema'], output_tokens,
                                      prompt['temperature'], remaining_time)
            if isinstance(route, dict):
                return _encode(route, max_result_bytes)
            model = route or model
            remaining_time()
        if lease.profile.name == 'cockpit:qwen' or model == 'cockpit:qwen':
            raise ValueError('Private runner route unavailable')
        residency = {} if self._keep_alive_policy is None else {
            'keep_alive': self._keep_alive_policy(model, len(lease.memory.data))}
        remaining = remaining_time() if self._seat_router else min(lease.timeout_seconds, lease.deadline - self._clock())
        if remaining <= 0:
            raise RuntimeError('model lease expired before HTTP')
        result = call_structured_local(
            prompt['messages'], prompt['schema'], model=model,
            context_tokens=lease.profile.context_tokens, output_tokens=output_tokens,
            timeout_seconds=remaining, temperature=prompt['temperature'],
            max_response_bytes=self.max_response_bytes,
            # Prompt accounting excludes the bounded model/options HTTP envelope.
            max_request_bytes=max_request_bytes + 1024,
            before_send=(None if self._check_pending is None
                         else lambda: self._check_pending(lease)), **residency)
        return _encode(result, max_result_bytes)


@dataclass(frozen=True)
class RuntimeSnapshot:
    started: bool
    closed: bool
    workers_alive: int
    population: int
    queued: int
    inflight: int
    retained_jobs: int
    retained_results: int
    reserved_bytes: int
    reserved_model_mib: int


@dataclass
class _Job:
    ticket: policy.Ticket
    state: str = 'queued'
    lease: policy.Lease | None = None
    inference_deadline: float | None = None
    result: policy.Completion | None = None
    retired: str | None = None
    detached: bool = False


class SharedModelRuntime:
    """Own and serialize one scheduler; at most max_inflight fixed workers.

    submit/take are nonblocking. request is a bounded blocking bridge for the
    existing Session proposal worker. Completed-but-unread results consume an
    outstanding-job slot, so a slow consumer cannot create an unbounded outbox.
    """
    def __init__(self, *, limits=None, profiles=None, installed_models=(),
                 executor=None, clock=time.monotonic, inventory_check=None, keep_alive_policy=None, seat_router=None):
        self._scheduler = policy.SharedModelScheduler(
            limits=limits, profiles=profiles, installed_models=installed_models)
        self.limits = self._scheduler.limits
        if inventory_check is not None and not callable(inventory_check):
            raise ValueError('inventory check must be callable')
        self._inventory_check = inventory_check
        if keep_alive_policy is not None and (not callable(keep_alive_policy) or executor is not None):
            raise ValueError('model residence policy requires the built-in executor')
        self._executor = executor if executor is not None else OllamaLeaseExecutor(
            clock=clock, check_pending=self._check_pending, keep_alive_policy=keep_alive_policy, seat_router=seat_router)
        if not callable(self._executor) or not callable(clock):
            raise ValueError('executor and clock must be callable')
        self._clock = clock
        self._condition = threading.Condition()
        self._workers = []
        self._owners = {}
        self._jobs = {}
        self._sequences = {}
        self._model_notice = None
        self._started = False
        self._closed = False
        self._max_pending = self.limits.max_queued + self.limits.max_inflight

    @property
    def model_notice(self):
        """Last current transport outcome for the operator, never player context."""
        with self._condition:
            return None if self._closed else self._model_notice

    def start(self):
        """Explicit opt-in. Disabled runtimes refuse before creating threads."""
        with self._condition:
            if self._closed:
                raise RuntimeError('shared model runtime is closed')
            if not self.limits.enabled:
                return False
            if self._started:
                return True
            self._started = True
            try:
                for number in range(self.limits.max_inflight):
                    thread = threading.Thread(target=self._work,
                        name=f'ehr-shared-model-{number}', daemon=True)
                    thread.start()
                    self._workers.append(thread)
            except BaseException:
                self._closed = True
                self._condition.notify_all()
                raise
            return True

    def register(self, scope):
        with self._condition:
            if self._closed:
                raise RuntimeError('shared model runtime is closed')
            previous = self._owners.get(scope.actor) if type(scope) is policy.Scope else None
            if previous is not None:
                self._invalidate_locked(previous)
            owner = self._scheduler.register(scope)
            self._owners[scope.actor] = owner
            self._sequences[owner] = 0
            return owner

    def rotate(self, owner, scope):
        """Retire context and replace live membership atomically, without I/O."""
        with self._condition:
            if (self._closed or type(scope) is not policy.Scope
                    or type(owner) is not policy.ActorHandle
                    or self._owners.get(scope.actor) is not owner):
                return None  # An obsolete adapter cannot reclaim a replacement.
            self._invalidate_locked(owner)
            return self.register(scope)

    def is_current(self, owner):
        with self._condition:
            return (not self._closed and type(owner) is policy.ActorHandle
                    and self._owners.get(owner.scope.actor) is owner)

    def _invalidate_locked(self, owner):
        changed = self._scheduler.invalidate(owner)
        if changed:
            self._owners.pop(owner.scope.actor, None)
            self._sequences.pop(owner, None)
            for job in self._jobs.values():
                if job.ticket.owner is owner:
                    job.retired = 'stale-owner'
                    if job.state != 'running':
                        job.state, job.result = 'done', policy.Completion('stale-owner')
            self._condition.notify_all()
        return changed

    def invalidate(self, owner):
        with self._condition:
            return self._invalidate_locked(owner)

    def _expire_locked(self, now):
        self._scheduler.expire(now)
        for job in self._jobs.values():
            deadline = job.inference_deadline if job.inference_deadline is not None else job.ticket.deadline
            if deadline <= now and job.retired is None:
                if job.state == 'running':
                    self._model_notice = 'timeout'
                job.retired = 'expired'
                if job.state != 'running':
                    job.state, job.result = 'done', policy.Completion('expired')

    def _submit_locked(self, owner, sequence, memory, deadline):
        now = self._clock()
        self._expire_locked(now)
        if self._closed:
            return policy.Admission('closed')
        if not self._started:
            return policy.Admission('not-started' if self.limits.enabled else 'disabled')
        if len(self._jobs) >= self._max_pending:
            return policy.Admission('outstanding-job-limit')
        if sum(job.ticket.owner is owner for job in self._jobs.values()) >= self.limits.max_queued_per_actor + 1:
            return policy.Admission('actor-outstanding-job-limit')
        admission = self._scheduler.submit(owner, sequence, memory, deadline=deadline, now=now)
        if admission.ticket is not None:
            self._jobs[admission.ticket] = _Job(admission.ticket)
            self._sequences[owner] = max(sequence, self._sequences.get(owner, 0))
            self._condition.notify_all()
        return admission

    def submit(self, owner, sequence, memory, *, deadline):
        with self._condition:
            return self._submit_locked(owner, sequence, memory, deadline)

    def _cancel_locked(self, ticket):
        job = self._jobs.get(ticket)
        if job is None:
            return False
        changed = self._scheduler.cancel(ticket)
        if changed or (job.state == 'done' and job.retired is None):
            job.retired = 'cancelled'
            if job.state != 'running':
                job.state, job.result = 'done', policy.Completion('cancelled')
            self._condition.notify_all()
            return True
        return False

    def cancel(self, ticket):
        """Retire a proposal; never report an in-flight worker as returned."""
        with self._condition:
            return self._cancel_locked(ticket)

    def forget(self, ticket):
        """Discard a result/request, retaining an in-flight reservation if needed."""
        with self._condition:
            job = self._jobs.get(ticket)
            if job is None:
                return False
            self._cancel_locked(ticket)
            if job.state == 'running':
                job.detached = True
            else:
                del self._jobs[ticket]
            return True

    def take(self, ticket):
        """Consume a completion once, only after actual return (or no dispatch)."""
        with self._condition:
            self._expire_locked(self._clock())
            job = self._jobs.get(ticket)
            if job is None or job.state != 'done':
                return None
            del self._jobs[ticket]
            return job.result

    def request(self, owner, messages, schema, *, temperature=0.6,
                max_output_tokens=None, timeout_seconds=10.):
        """Prepare immutable actor bytes, queue inference, consume its JSON reply."""
        _seconds(timeout_seconds)
        if timeout_seconds <= 0:
            raise RuntimeError('model request expired')
        with budget_diagnostics.stage('request'):
            data = prepare_prompt(messages, schema, temperature=temperature,
                max_output_tokens=max_output_tokens, max_bytes=self.limits.max_request_bytes)
        with self._condition:
            if owner not in self._sequences:
                raise RuntimeError('model actor is no longer current')
            sequence = self._sequences[owner] + 1
            self._sequences[owner] = sequence
            admission = self._submit_locked(owner, sequence, policy.ActorMemory(owner, data),
                self._clock() + min(timeout_seconds, self.limits.max_request_seconds))
            if admission.ticket is None:
                raise RuntimeError('model request unavailable: ' + admission.status)
            ticket = admission.ticket
            try:
                while True:
                    now = self._clock()
                    self._expire_locked(now)
                    job = self._jobs.get(ticket)
                    if job is None or job.retired is not None or self._closed:
                        raise RuntimeError('model request retired')
                    if job.state == 'done':
                        result = job.result
                        if result.status != 'accepted':
                            raise RuntimeError('model proposal unavailable')
                        value = json.loads(result.data.decode('utf-8'))
                        if type(value) is not dict:
                            raise RuntimeError('model proposal is not an object')
                        return value
                    deadline = job.inference_deadline if job.inference_deadline is not None else ticket.deadline
                    self._condition.wait(min(.25, max(.001, deadline - now)))
            finally:
                self.forget(ticket)

    def _check_pending(self, lease):
        """Recheck retirement after blocking I/O, without holding a lock over I/O."""
        with self._condition:
            job = self._jobs.get(lease.ticket)
            remaining = lease.deadline - self._clock()
            if (job is None or job.lease is not lease or job.retired is not None
                    or job.detached or not self.is_current(lease.ticket.owner)
                    or remaining <= 0):
                raise RuntimeError('model request retired before dispatch')
            return remaining

    def _work(self):
        while True:
            with self._condition:
                if self._closed:
                    return
                now = self._clock()
                self._expire_locked(now)
                # Idle workers must not initialize tier/cooldown at population
                # zero before the embedding application registers its Sessions.
                lease = self._scheduler.dispatch(now) if self._scheduler.queued else None
                if lease is None:
                    self._condition.wait(.25)
                    continue
                job = self._jobs[lease.ticket]
                job.state, job.lease = 'running', lease
                job.inference_deadline = lease.deadline
            # No scheduler state or admission lock is touched during HTTP.
            data = None
            failure = 'inference'
            try:
                if self._inventory_check is not None:
                    from setup_preflight import ModelIdentityMismatch
                    failure = 'inventory'
                    try:
                        self._inventory_check(lease.profile.name, self._check_pending(lease))
                    except ModelIdentityMismatch:
                        failure = 'identity'
                        raise
                    self._check_pending(lease)
                    failure = 'inference'
                data = self._executor(lease, max_result_bytes=self.limits.max_result_bytes,
                                      max_request_bytes=self.limits.max_request_bytes)
            except BaseException:
                # A returned failure still releases exactly this lease. Never
                # persist exception text that might contain another actor's data.
                pass
            finally:
                with self._condition:
                    result = self._scheduler.complete(lease, data, now=self._clock())
                    # A late return after cancellation, timeout or owner rotation
                    # cannot erase a warning or create a new one.
                    if job.retired is None and self.is_current(lease.ticket.owner):
                        if result.status == 'accepted':
                            self._model_notice = None
                        elif result.status == 'invalid-result':
                            self._model_notice = failure
                        elif result.status == 'expired':
                            self._model_notice = 'timeout'
                    job.state, job.result = 'done', result
                    # The policy no longer retains this lease. Drop its prompt
                    # here too; a bounded unread result needs no input context.
                    job.lease = None
                    if job.detached or self._closed:
                        self._jobs.pop(lease.ticket, None)
                    self._condition.notify_all()
            # Do not keep a returned prompt/result in an idle worker's locals.
            lease = job = result = data = None

    def snapshot(self):
        with self._condition:
            self._expire_locked(self._clock())
            s = self._scheduler
            return RuntimeSnapshot(self._started, self._closed,
                sum(thread.is_alive() for thread in self._workers), s.population,
                s.queued, s.inflight, len(self._jobs),
                sum(job.state == 'done' for job in self._jobs.values()),
                s.reserved_bytes(), s.reserved_model_mib)

    def close(self, *, timeout=0.):
        """Stop admission and retire all work. True means every worker exited.

        False is an honest pending drain. Repeated close() can await that same
        pool; it never starts replacement workers or frees a hung lease.
        """
        _seconds(timeout)
        with self._condition:
            self._closed = True
            for owner in tuple(self._owners.values()):
                self._invalidate_locked(owner)
            self._jobs = {ticket: job for ticket, job in self._jobs.items()
                          if job.state == 'running'}
            for job in self._jobs.values():
                job.detached = True
            self._condition.notify_all()
            workers = tuple(self._workers)
        deadline = time.monotonic() + timeout
        for worker in workers:
            if worker is not threading.current_thread():
                worker.join(max(0., deadline - time.monotonic()))
        return not any(worker.is_alive() for worker in workers)


class SharedModelProposals:
    """Existing Session proposal interface routed through a shared runtime.

    The existing at-most-two proposal threads only prepare/consume prompts; all
    inference runs in the runtime's fixed pool. No gameplay decision executes in
    the scheduler lock. Each context replacement gets a fresh owner generation.
    """
    def __init__(self, runtime, scope, *, diagnose_prompt_budget=True):
        from session_io import PriorityProposals
        if type(runtime) is not SharedModelRuntime or type(scope) is not policy.Scope:
            raise ValueError('explicit runtime and actor scope are required')
        if not runtime.limits.enabled:
            raise ValueError('shared model runtime must be explicitly enabled')
        if type(diagnose_prompt_budget) is not bool:
            raise ValueError('prompt budget diagnostics must be boolean')
        self.runtime, self.scope = runtime, scope
        self._proposals = PriorityProposals()
        self._owner = runtime.register(scope)
        self._context = None
        self._lock = threading.RLock()
        self._closed = False
        self._diagnose_prompt_budget = diagnose_prompt_budget
        self._budget_recorder = None

    def prompt_budget_snapshot(self):
        """Pull only: latest measured stages for this current owner/proposal.

        Empty means disabled, absent or stale. These byte measurements are not
        admission, token fit, inference success, or gameplay authority.
        """
        with self._lock:
            recorder, owner = self._budget_recorder, self._owner
        if recorder is None:
            return ()
        try:
            snapshot = recorder.snapshot()
        except Exception:
            return ()
        with self._lock, self.runtime._condition:
            if (self._closed or recorder is not self._budget_recorder
                    or owner is not self._owner or not self.runtime.is_current(owner)):
                return ()
            return snapshot

    @property
    def kind(self):
        with self._lock:
            return self._proposals.kind

    @property
    def busy(self):
        with self._lock:
            return self._closed or self._proposals.busy

    @property
    def occupied(self):
        # A finished proposal still owns its observation guards until taken.
        with self._lock:
            return self._closed or self._proposals.occupied

    @property
    def has_result(self):
        with self._lock:
            return not self._closed and self._proposals.has_result

    def invalidate(self):
        with self._lock:
            if self._closed:
                if self._owner is not None:
                    self.runtime.invalidate(self._owner)
                self._owner = None
            else:
                self._owner = self.runtime.rotate(self._owner, self.scope)
            self._context = None
            self._proposals.invalidate()
            self._budget_recorder = None

    def submit(self, context, kind, decide):
        from ollama_client import structured_backend
        with self._lock:
            if self._closed:
                return False
            if not self.runtime.is_current(self._owner):
                self.invalidate()
                return False
            if (context != self._context or
                    (self._proposals.busy and
                     self._proposals.PRIORITY.get(kind, 0) > self._proposals.PRIORITY.get(self.kind, 0))):
                self.invalidate()
            if self._owner is None:
                return False  # The shared runtime has closed; never fall back.
            self._context = copy.deepcopy(context)
            owner = self._owner
            try:
                recorder = budget_diagnostics.BudgetRecorder() if self._diagnose_prompt_budget else None
            except Exception:
                recorder = None
            def work():
                bound_limits = self.runtime.limits
                max_request_bytes = bound_limits.max_request_bytes
                if type(max_request_bytes) is not int or max_request_bytes < 1:
                    raise ValueError('byte limit must be a positive integer')
                def request(messages, schema, **settings):
                    return self.runtime.request(owner, messages, schema, **settings)
                def prompt_preparer(messages, schema, *, temperature, max_output_tokens):
                    # Pure preparation against this binding's captured cap. Actual
                    # request and HTTP-envelope checks still use current limits.
                    try:
                        return prepare_prompt(messages, schema, temperature=temperature,
                            max_output_tokens=max_output_tokens, max_bytes=max_request_bytes)
                    except PromptBudgetExceeded:
                        return None
                with budget_diagnostics.bind(recorder), structured_backend(request, prompt_preparer=prompt_preparer):
                    return decide()
            submitted = self._proposals.submit(context, kind, work)
            if submitted:
                self._budget_recorder = recorder
            return submitted

    def take(self, context):
        # Consume the already-produced tuple atomically with owner verification.
        # This invokes no policy/model/gameplay callback under the runtime lock.
        with self._lock, self.runtime._condition:
            if context != self._context or not self.runtime.is_current(self._owner):
                self.invalidate()
                return None
            return self._proposals.take(context)

    def close(self):
        with self._lock:
            self._closed = True
            self.invalidate()
