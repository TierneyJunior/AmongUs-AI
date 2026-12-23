"""Explicit-start, observation-only headless runtime over owned inherited pipes.

The packaged sidecar currently offers a synthetic replay only. This module does
not launch a native game, install/start Ollama, construct a local-HUD Session, or
provide gameplay authority. One shared fixed model pool serves two stable slots.
"""
from __future__ import annotations

from dataclasses import dataclass, replace
import json
from pathlib import Path
import queue
import subprocess
import threading
import time
from uuid import uuid4

import peer_sidecar_contract as ipc
import shared_model_runtime as models
import shared_model_scheduler as scheduler

PROPOSAL_SECONDS = 2.
WAIT_SCHEMA = {'type': 'object', 'properties': {
    'choice': {'type': 'string', 'enum': ['wait']}},
    'required': ['choice'], 'additionalProperties': False}


class PipeSidecar:
    """One bounded source process; construction performs no I/O.

    The executable path must designate a dotnet host. The DLL is a fixed bundled
    artifact, not an IPC/user/model-supplied executable. Reader and writer have
    separate bounded queues so neither inference nor a full pipe blocks receive.
    """
    def __init__(self, dotnet_path, *, repository_root=None):
        self.dotnet_path = Path(dotnet_path)
        self.repository_root = (Path(repository_root) if repository_root is not None
                                else Path(__file__).parent.parent)
        self.dll_path = self.repository_root / (
            'tools/headless_runtime_host/bin/Release/net8.0/HeadlessRuntimeHost.dll')
        self._incoming = queue.Queue(maxsize=ipc.MAX_QUEUE)
        self._outgoing = queue.Queue(maxsize=ipc.MAX_QUEUE)
        self._lock = threading.Lock()
        self._process = None
        self._reader = self._writer = None
        self._started = self._stopping = self._eof = False
        self._failure = None
        self._stopped_ack = False

    @property
    def failure(self):
        with self._lock:
            return self._failure

    @property
    def pending(self):
        return not self._incoming.empty()

    @property
    def process_id(self):
        return None if self._process is None else self._process.pid

    def _fail(self, status):
        with self._lock:
            if self._failure is None:
                self._failure = status

    def start(self, start_command):
        if self._started:
            raise RuntimeError('source cannot be restarted')
        frame = ipc.encode_frame(start_command)
        if (not self.dotnet_path.is_absolute()
                or self.dotnet_path.name.lower() not in ('dotnet', 'dotnet.exe')
                or not self.dotnet_path.is_file() or not self.dll_path.is_file()):
            raise ValueError('the installed dotnet host and bundled sidecar are required')
        self._started = True
        try:
            self._process = subprocess.Popen(
                [str(self.dotnet_path), str(self.dll_path.absolute()),
                 '--synthetic-replay-only'],
                stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                stderr=subprocess.DEVNULL, shell=False, bufsize=0,
                close_fds=True)
            self._outgoing.put_nowait(frame)
            self._reader = threading.Thread(target=self._read, name='ehr-sidecar-read',
                                            daemon=True)
            self._writer = threading.Thread(target=self._write, name='ehr-sidecar-write',
                                            daemon=True)
            self._reader.start()
            self._writer.start()
        except BaseException:
            self._fail('source-start-failed')
            if self._process is not None:
                self._process.kill()
                self._process.wait()
                for thread in (self._reader, self._writer):
                    if thread is not None and thread.ident is not None:
                        thread.join()
                self._process.stdin.close()
                self._process.stdout.close()
            raise

    def _read(self):
        try:
            while True:
                frame = self._process.stdout.readline(ipc.MAX_FRAME_BYTES + 1)
                if not frame:
                    self._eof = True
                    if not self._stopping:
                        self._fail('source-eof')
                    return
                try:
                    event = ipc.decode_frame(frame)
                except ipc.ProtocolError:
                    self._fail('source-protocol-failed')
                    # Keep consuming bounded chunks after invalidation. Leaving
                    # stdout unread could deadlock the child's final drain.
                    continue
                if event['type'] == 'stopped':
                    self._stopped_ack = event['drained']
                if self.failure:
                    continue
                try:
                    self._incoming.put_nowait(event)
                except queue.Full:
                    self._fail('source-event-backpressure')
                    # Delivery is retired, but the reader must drain stdout
                    # until the same physical source process actually exits.
        except (OSError, ValueError, ipc.ProtocolError):
            self._fail('source-protocol-failed')

    def _write(self):
        try:
            while True:
                try:
                    frame = self._outgoing.get(timeout=.05)
                except queue.Empty:
                    if self._process.poll() is not None:
                        return
                    continue
                if frame is None:
                    return
                view = memoryview(frame)
                while view:
                    written = self._process.stdin.write(view)
                    if not written:
                        raise BrokenPipeError()
                    view = view[written:]
                self._process.stdin.flush()
        except (OSError, ValueError):
            if not self._stopping:
                self._fail('source-write-failed')
        finally:
            try:
                self._process.stdin.close()
            except (OSError, ValueError):
                pass

    def send(self, command):
        frame = ipc.encode_frame(command)
        if not self._started or self._stopping or self.failure:
            return False
        try:
            self._outgoing.put_nowait(frame)
            return True
        except queue.Full:
            return False

    def receive(self):
        """Drain the bounded current batch without waiting."""
        result = []
        for _ in range(ipc.MAX_QUEUE):
            try:
                result.append(self._incoming.get_nowait())
            except queue.Empty:
                break
        return tuple(result)

    def begin_stop(self, stop_command):
        if self._stopping:
            return
        frame = ipc.encode_frame(stop_command)
        self._stopping = True
        # Revoke queued proposals before enqueueing stop; an already written
        # proposal retains its original context and cannot acquire a new ref.
        while True:
            try:
                self._outgoing.get_nowait()
            except queue.Empty:
                break
        if self._process is not None and self._process.poll() is None:
            self._outgoing.put_nowait(frame)
            self._outgoing.put_nowait(None)

    def drain(self, *, timeout=0.):
        """True means this same process and its pipe threads actually exited."""
        if type(timeout) not in (int, float) or not 0 <= timeout <= 3600:
            raise ValueError('invalid drain timeout')
        if not self._stopping:
            raise RuntimeError('source stop must begin before drain')
        if self._process is None:
            return True
        deadline = time.monotonic() + timeout
        try:
            self._process.wait(timeout=max(0., deadline - time.monotonic()))
        except subprocess.TimeoutExpired:
            return False
        for thread in (self._reader, self._writer):
            if thread is not None and thread.ident is not None:
                thread.join(max(0., deadline - time.monotonic()))
        drained = all(thread is None or not thread.is_alive()
                      for thread in (self._reader, self._writer))
        if drained:
            self._process.stdout.close()
            if self._process.returncode != 0:
                self._fail('source-process-failed')
            elif not self._stopped_ack:
                self._fail('source-unacknowledged-exit')
        return drained

    def cancel_process(self):
        """Explicitly cancel only our child; never the externally owned daemon."""
        if self._process is not None and self._process.poll() is None:
            self._fail('source-cancelled')
            self._process.terminate()


@dataclass(frozen=True)
class PendingProposal:
    owner: scheduler.ActorHandle
    ticket: scheduler.Ticket
    observation: ipc.Observation
    expires_at: float
    completion: scheduler.Completion | None = None


@dataclass(frozen=True)
class SentProposal:
    owner: scheduler.ActorHandle
    observation: ipc.Observation
    expires_at: float
    request_id: int


@dataclass
class _Actor:
    slot: str
    owner: scheduler.ActorHandle
    observation: ipc.Observation | None = None
    highest_context: ipc.ActorContext | None = None
    highest_motion: ipc.MotionProjection | None = None
    highest_subject: ipc.SubjectProjection | None = None
    highest_motion_at: float = 0.
    observation_expires_at: float = 0.
    observation_received_at: float = 0.
    pending: PendingProposal | None = None
    sent: SentProposal | None = None
    sequence: int = 0
    stopped: bool = False
    source_drained: bool = False
    last_status: str = 'idle'
    accepted: int = 0


@dataclass(frozen=True)
class ActorSnapshot:
    slot: str
    owner_key: str
    owner_generation: int
    context: ipc.ActorContext | None
    status: str
    stopped: bool
    source_drained: bool
    pending: bool
    accepted: int


@dataclass(frozen=True)
class SupervisorSnapshot:
    run_id: str
    state: str
    source_failure: str | None
    actors: tuple[ActorSnapshot, ...]
    model: models.RuntimeSnapshot


class HeadlessSupervisor:
    """One explicit source + inference lifecycle, never an existing-player Session."""
    def __init__(self, runtime, source, *, run_id=None, slots=ipc.SLOTS,
                 clock=time.monotonic):
        if type(runtime) is not models.SharedModelRuntime or not runtime.limits.enabled:
            raise ValueError('one explicitly enabled SharedModelRuntime is required')
        if tuple(slots) != ipc.SLOTS or len(set(slots)) != 2:
            raise ValueError('exactly two distinct immutable actor slots are required')
        if not callable(clock):
            raise ValueError('clock must be callable')
        self.run_id = str(uuid4()) if run_id is None else run_id
        ipc._uuid(self.run_id)
        self.runtime, self.source, self._clock = runtime, source, clock
        self._actors = {}
        self._state = 'created'
        self._request_id = 0
        self._sidecar_instance = None
        self._source_failure = None
        self._stop_requested = False

    def _command(self, kind, **fields):
        self._request_id += 1
        if self._request_id > ipc.MAX_INTEGER:
            raise RuntimeError('IPC request sequence exhausted')
        return ipc.command(kind, self._request_id, **fields)

    def _scope(self, slot, context=None):
        # Scope.actor is globally keyed. Keep it stable across rounds/reconnects;
        # fresh keys must never let a hung actor evade its held reservation.
        round_key = ('idle' if context is None else
                     f'{context.session_epoch}:{context.round_sequence}')
        return scheduler.Scope(self.run_id, round_key, f'{self.run_id}:{slot}')

    def start(self, *, scenario='valid'):
        if self._state != 'created':
            raise RuntimeError('supervisor cannot be restarted or replaced while draining')
        if self.runtime.limits.max_actors < len(ipc.SLOTS):
            raise ValueError('shared model capacity cannot hold both immutable slots')
        start = self._command('start', run_id=self.run_id, slots=list(ipc.SLOTS),
                              scenario=scenario)
        try:
            # Both idle owners count towards population before any work is
            # admitted. Registration itself is inside the cleanup boundary.
            for slot in ipc.SLOTS:
                self._actors[slot] = _Actor(slot, self.runtime.register(self._scope(slot)))
            self.runtime.start()
            self.source.start(start)
            self._state = 'running'
        except BaseException:
            self._source_failure = 'startup-failed'
            self.begin_stop()
            raise

    def _retire(self, actor, *, rotate=True):
        if actor.pending is not None:
            self.runtime.forget(actor.pending.ticket)
            actor.pending = None
        actor.sent = None
        actor.observation = None
        actor.observation_expires_at = 0.
        if rotate and not actor.stopped and not self._stop_requested:
            owner = self.runtime.rotate(actor.owner, self._scope(actor.slot))
            if owner is not None:
                actor.owner = owner
        else:
            self.runtime.invalidate(actor.owner)

    def _fail(self, status):
        if self._source_failure is None:
            self._source_failure = status
        self.begin_stop()

    def _event(self, event):
        ipc.validate(event, event=True)
        kind = event['type']
        if kind == 'ready':
            if self._sidecar_instance is not None:
                raise ipc.ProtocolError('duplicate sidecar handshake')
            self._sidecar_instance = event['sidecar_instance_id']
            return
        if kind == 'observation':
            observation = ipc.Observation.parse(event)
            context = observation.context
            if (context.run_id != self.run_id or self._sidecar_instance is None
                    or context.sidecar_instance_id != self._sidecar_instance):
                raise ipc.ProtocolError('foreign source context')
            actor = self._actors[context.slot]
            if actor.stopped or self._stop_requested:
                return
            prior = actor.observation
            if prior is not None and observation == prior:
                return  # A replay cannot refresh the original expiry.
            highest = actor.highest_context
            if highest is not None:
                # The bundled process owns one immutable controller per slot.
                # Replacing a controller requires a new supervisor lifecycle,
                # not recycling numeric epochs under an old process binding.
                if (context.controller_instance_id != highest.controller_instance_id
                        or context.observation_revision <= highest.observation_revision
                        or context.policy_revision < highest.policy_revision
                        or context.transport_epoch < highest.transport_epoch):
                    raise ipc.ProtocolError('observation lineage rollback')
                if context.transport_epoch == highest.transport_epoch:
                    if context.session_epoch < highest.session_epoch:
                        raise ipc.ProtocolError('session rollback')
                    if context.session_epoch == highest.session_epoch:
                        if context.round_sequence < highest.round_sequence:
                            raise ipc.ProtocolError('round rollback')
                        if context.round_sequence == highest.round_sequence:
                            if (context.subject_generation < highest.subject_generation
                                    or context.ship_generation < highest.ship_generation):
                                raise ipc.ProtocolError('binding rollback')
            same_binding = highest is not None and actor.highest_subject == observation.subject and all(
                getattr(context, key) == getattr(highest, key) for key in
                ('controller_instance_id', 'transport_epoch', 'session_epoch', 'round_sequence'))
            previous_motion = actor.highest_motion if same_binding else None
            motion = observation.motion
            if previous_motion is not None and motion is not None:
                if motion.revision < previous_motion.revision:
                    raise ipc.ProtocolError('motion sample rollback')
                if motion.revision == previous_motion.revision:
                    if replace(motion, sample_age_ms=0) != replace(previous_motion, sample_age_ms=0):
                        raise ipc.ProtocolError('motion sample identity changed')
                    # IPC snapshots/retries or identical-options subject generations may
                    # renew a wait token, never the same original sample age.
                    minimum_age = previous_motion.sample_age_ms + max(0, int(
                        (self._clock() - actor.highest_motion_at) * 1000))
                    motion = replace(motion, sample_age_ms=max(motion.sample_age_ms, minimum_age))
                    observation = replace(observation, motion=motion)
                elif motion.received_at_ms < previous_motion.received_at_ms:
                    raise ipc.ProtocolError('motion timestamp rollback')
            actor.highest_motion, actor.highest_motion_at = motion, self._clock()
            actor.highest_subject = observation.subject
            actor.highest_context = context
            self._retire(actor)
            owner = self.runtime.rotate(actor.owner, self._scope(actor.slot, context))
            if owner is None:
                return
            actor.owner, actor.observation = owner, observation
            actor.observation_received_at = self._clock()
            actor.observation_expires_at = actor.observation_received_at + PROPOSAL_SECONDS
            actor.last_status = 'observed'
        elif kind == 'unavailable':
            actor = self._actors[event['slot']]
            if not actor.stopped:
                self._retire(actor)
                actor.last_status = 'unavailable'
        elif kind == 'result':
            actor = self._actors[event['slot']]
            sent = actor.sent
            if sent is None or sent.request_id != event['request_id']:
                return  # Refused action probes and old receipts grant nothing.
            actor.sent = None
            if (actor.stopped or not self.runtime.is_current(sent.owner)
                    or actor.observation != sent.observation
                    or self._clock() >= sent.expires_at
                    or event['context'] != sent.observation.context.to_wire()
                    or event['observation_ref'] != sent.observation.observation_ref):
                actor.last_status = 'stale'
                return
            actor.last_status = event['status']
            if event['status'] == 'accepted':
                actor.accepted += 1
        elif kind == 'actor_stopped':
            actor = self._actors[event['slot']]
            if not actor.stopped:
                raise ipc.ProtocolError('unsolicited actor stop')
            actor.source_drained = event['drained']
        elif kind == 'stopped':
            if not self._stop_requested:
                raise ipc.ProtocolError('unsolicited source stop')
        elif kind == 'error':
            self._fail(event['code'])

    def _consume(self, actor):
        pending = actor.pending
        if pending is None:
            return
        if (actor.observation != pending.observation
                or not self.runtime.is_current(pending.owner)
                or self._clock() >= pending.expires_at):
            self.runtime.forget(pending.ticket)
            actor.pending, actor.last_status = None, 'stale'
            return
        if self.source.pending:
            return  # Drain source events before inspecting any completion.
        result = pending.completion or self.runtime.take(pending.ticket)
        if result is None:
            return
        if self.source.pending:
            # A receipt/observation arrived during take. Retain at most one
            # bounded completion per actor with the same original provenance.
            actor.pending = replace(pending, completion=result)
            return
        actor.pending = None
        if (result.status != 'accepted' or result.owner is not pending.owner
                or result.sequence != pending.ticket.sequence):
            actor.last_status = result.status
            return
        try:
            choice = json.loads(result.data.decode('utf-8'),
                                object_pairs_hook=ipc._pairs)
        except (ValueError, TypeError, UnicodeError, AttributeError, RecursionError):
            actor.last_status = 'invalid-model-proposal'
            return
        if choice != {'choice': 'wait'} or type(choice) is not dict:
            actor.last_status = 'unsupported-model-proposal'
            return
        # Recheck receive pressure and the *original* context/ref/expiry. Never
        # obtain a fresh observation token on behalf of an old model completion.
        if self.source.pending:
            actor.pending = replace(pending, completion=result)
            return
        if (self.source.failure or self._clock() >= pending.expires_at
                or not self.runtime.is_current(pending.owner)):
            actor.last_status = 'stale'
            return
        command = self._command('propose_wait', slot=actor.slot,
            context=pending.observation.context.to_wire(),
            observation_ref=pending.observation.observation_ref, choice='wait')
        if self.source.send(command):
            actor.sent = SentProposal(pending.owner, pending.observation,
                                      pending.expires_at, command['request_id'])
            actor.last_status = 'proposal-sent'
        else:
            actor.last_status = 'source-backpressure'

    def _submit(self, actor):
        if (actor.stopped or actor.observation is None or actor.pending is not None
                or actor.sent is not None or actor.last_status != 'observed'
                or self.source.pending or self.source.failure):
            return
        expires = actor.observation_expires_at
        if self._clock() >= expires:
            actor.last_status = 'observation-expired'
            return
        # Own receive-only values. Raw speed is not native movement permission.
        motion = None if actor.observation.motion is None else actor.observation.motion.to_wire()
        if motion is not None:
            motion['sample_age_ms'] += max(0, int((self._clock() - actor.observation_received_at) * 1000))
        content = json.dumps({'observation_only': True,
            'subject': actor.observation.subject.to_wire(), 'motion': motion,
            'general_options': None if actor.observation.general_options is None else actor.observation.general_options.to_wire(),
            'allowed_choices': ['wait']},
            separators=(',', ':'))
        try:
            data = models.prepare_prompt([{'role': 'system', 'content':
                'This is observation-only synthetic replay. Propose only wait. '
                'Received role/options are observations, not role authority. No gameplay action is available.'},
                {'role': 'user', 'content': content}], WAIT_SCHEMA,
                temperature=0., max_output_tokens=16,
                max_bytes=self.runtime.limits.max_request_bytes)
        except ValueError:
            actor.last_status = 'prompt-budget-refused'
            return
        actor.sequence += 1
        admission = self.runtime.submit(actor.owner, actor.sequence,
            scheduler.ActorMemory(actor.owner, data), deadline=expires)
        actor.last_status = admission.status
        if admission.ticket is not None:
            actor.pending = PendingProposal(actor.owner, admission.ticket,
                                            actor.observation, expires)

    def tick(self):
        """Bounded nonblocking pump: receive first, consume, then submit."""
        if self._state == 'created':
            raise RuntimeError('explicit start required')
        try:
            for event in self.source.receive():
                self._event(event)
        except (ipc.ProtocolError, KeyError, ValueError, TypeError):
            self._fail('source-protocol-failed')
        if self.source.failure:
            self._fail(self.source.failure)
        if self._stop_requested:
            return self.snapshot()
        for actor in self._actors.values():
            self._consume(actor)
        for actor in self._actors.values():
            self._submit(actor)
        return self.snapshot()

    def request_snapshot(self, slot):
        ipc._slot(slot)
        actor = self._actors[slot]
        if actor.stopped or self._stop_requested:
            return False
        # Revoke immediately, not only when the replacement event arrives.
        self._retire(actor)
        actor.last_status = 'snapshot-pending'
        return self.source.send(self._command('snapshot', slot=slot))

    def replay_round(self, slot):
        ipc._slot(slot)
        actor = self._actors[slot]
        if actor.stopped or self._stop_requested:
            return False
        self._retire(actor)
        actor.last_status = 'round-pending'
        return self.source.send(self._command('replay_round', slot=slot))

    def replay_advance(self, milliseconds):
        return (not self._stop_requested and self.source.send(
            self._command('replay_advance', milliseconds=milliseconds)))

    def probe_forbidden_action(self, slot, action):
        """Synthetic test-only refusal probe, never an action driver."""
        return (not self._stop_requested and self.source.send(
            self._command('forbidden_action', slot=slot, action=action)))

    def stop_actor(self, slot):
        ipc._slot(slot)
        actor = self._actors[slot]
        if actor.stopped and actor.last_status != 'stop-backpressure':
            return True
        actor.stopped, actor.last_status = True, 'stopping'
        self._retire(actor, rotate=False)
        sent = self.source.send(self._command('stop_actor', slot=slot))
        if not sent:
            # No fallback action and no claim the peer stopped. Other actor's
            # owner remains valid; caller may retry the same bounded stop.
            actor.last_status = 'stop-backpressure'
        return sent

    def begin_stop(self):
        if self._stop_requested:
            return
        self._stop_requested, self._state = True, 'draining'
        for actor in self._actors.values():
            actor.stopped = True
            self._retire(actor, rotate=False)
        # Begin source stop BEFORE waiting for any model call to return.
        self.source.begin_stop(self._command('stop'))
        self.runtime.close(timeout=0.)

    def close(self, *, timeout=0.):
        if type(timeout) not in (int, float) or not 0 <= timeout <= 3600:
            raise ValueError('invalid drain timeout')
        self.begin_stop()
        deadline = time.monotonic() + timeout
        source_done = self.source.drain(timeout=max(0., deadline - time.monotonic()))
        model_done = self.runtime.close(timeout=max(0., deadline - time.monotonic()))
        if source_done:
            for actor in self._actors.values():
                actor.source_drained = True
        if self.source.failure and self._source_failure is None:
            self._source_failure = self.source.failure
        if source_done and model_done:
            self._state = 'faulted-drained' if self._source_failure else 'drained'
        return source_done and model_done

    def snapshot(self):
        return SupervisorSnapshot(self.run_id, self._state, self._source_failure,
            tuple(ActorSnapshot(actor.slot, actor.owner.scope.actor,
                actor.owner.generation,
                None if actor.observation is None else actor.observation.context,
                actor.last_status, actor.stopped, actor.source_drained,
                actor.pending is not None or actor.sent is not None, actor.accepted)
                for actor in self._actors.values()), self.runtime.snapshot())


def main(argv=None):
    import argparse
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--live', action='store_true')
    parser.parse_args(argv)
    parser.error('live operation is disabled; run the explicit offline integration tests')


if __name__ == '__main__':
    main()
