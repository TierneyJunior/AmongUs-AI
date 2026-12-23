"""One serialized state/movement connection shared by a continuous session.

No module-level connection, worker, inference, or gameplay action starts on
import. Skill generations prevent obsolete workers from sending cleanup into
another skill's control interval.
"""
from __future__ import annotations

import copy
from contextlib import contextmanager
import json
import math
import socket
import threading
import time
import uuid
import native_intent
from typing import Callable

MAX_BYTES = 1024 * 1024


class SkillCancelled(Exception):
    """An old skill must stop without retrying or sending cleanup actions."""


class SharedBridge:
    # Legacy injected transports do not advertise the focused queue contract.
    require_stop_receipt = False

    def __init__(self, host='127.0.0.1', port=47777, *, timeout=1.0,
                 connect: Callable = socket.create_connection):
        if host not in ('127.0.0.1', 'localhost', '::1'):
            raise ValueError('session bridge must remain local')
        if type(port) is not int or not 1 <= port <= 65535:
            raise ValueError("invalid bridge port")
        if isinstance(timeout, bool) or not isinstance(timeout, (int, float)) or not math.isfinite(timeout) or not 0 < timeout <= 5:
            raise ValueError("bridge timeout must be finite and bounded")
        self.host, self.port, self.timeout = host, port, timeout
        self._connect = connect
        self._socket = None
        self._lock = threading.RLock()
        self._generation = 0
        self._intent_enabled=False;self._intent_supported=False
        self._intent_token=None;self._intent_generation=None
        self._input_guard=None;self._input_epoch=None;self._movement_owner=None;self._movement_receipt=None
        self._conversation_observer = None

    def set_conversation_observer(self, observer):
        """Observe state under the same lock that fences the action send."""
        with self._lock:
            self._conversation_observer = observer

    def set_input_guard(self, guard, *, execution_epoch=None):
        """Attach the Session policy without connecting or changing native state."""
        with self._lock:self._input_guard,self._input_epoch=guard,execution_epoch

    def owns_stop(self, payload, generation=None):
        """Only exact release of this connection's previously submitted movement."""
        with self._lock:
            if self._movement_owner is None:return False
            if generation is not None and generation != self._movement_owner:return False
            if payload == {'action':'stop'}:return True
            return self._movement_receipt is not None and payload == self._movement_receipt

    @property
    def generation(self):
        with self._lock:
            return self._generation

    def generation_nowait(self):
        """Optional perception must not wait behind a control transaction."""
        if not self._lock.acquire(blocking=False):raise TimeoutError('bridge control transaction busy')
        try:return self._generation
        finally:self._lock.release()

    @contextmanager
    def _transaction(self,timeout_limit=None):
        if timeout_limit is not None and (type(timeout_limit) not in (int,float)
                or not math.isfinite(timeout_limit) or not 0<timeout_limit<=self.timeout):
            raise ValueError('invalid bounded bridge transaction')
        budget=self.timeout if timeout_limit is None else timeout_limit
        deadline=time.monotonic()+budget
        if timeout_limit is None:
            self._lock.acquire()
            # Preserve ordinary transactions' original post-lock timeout.
            deadline=time.monotonic()+self.timeout
        elif not self._lock.acquire(timeout=max(0.,deadline-time.monotonic())):
            # No bytes sent: abstain without dropping the active control owner.
            raise TimeoutError('bridge control transaction busy')
        try:yield deadline
        finally:self._lock.release()

    @property
    def connected(self):
        with self._lock:return self._socket is not None

    def enable_native_intents(self):
        # Explicit execution-mode configuration only; this makes no connection.
        with self._lock:self._intent_enabled=True

    def new_generation(self):
        with self._lock:
            self._generation += 1
            if self._intent_enabled and self._intent_supported:
                previous=self._intent_token;nonce=uuid.uuid4().hex
                self._intent_generation=None
                try:
                    result=self.request(json.dumps({'action':'intent_rotate','intentContext':previous,'intentNonce':nonce}))
                    current=result.get('intentContextToken')
                    if (result.get('ok') is not True or result.get('parsedAction')!='intent_rotate'
                            or type(result.get('nativeIntentVersion')) is not int or result['nativeIntentVersion']!=1
                            or result.get('intentNonce')!=nonce or not native_intent.valid_token(current) or current==previous):
                        raise ValueError('invalid rotation acknowledgement')
                    self._intent_token=current;self._intent_generation=self._generation
                except (OSError,RuntimeError,ValueError,TypeError,KeyError):
                    self._drop()
                    raise RuntimeError('native intent rotation unconfirmed; connection closed without retry') from None
            return self._generation

    def bind_intent(self,generation,payload):
        with self._lock:
            self.check_generation(generation)
            result=copy.deepcopy(payload)
            if result.get('action') in native_intent.ACTIONS and self._intent_supported:
                if (self._intent_generation!=generation or not native_intent.valid_token(self._intent_token)
                        or result.get('intentToken',self._intent_token)!=self._intent_token):
                    raise SkillCancelled('native intent does not belong to this worker generation')
                result['intentToken']=self._intent_token
            return result

    def _observe_intent(self,state):
        supported=native_intent.supported(state)
        current=native_intent.token(state) if supported else None
        if self._intent_supported and not supported:
            raise ValueError('negotiated native intent protocol disappeared')
        if supported:
            if current is None:raise ValueError('native intent metadata unavailable')
            if self._intent_generation==self._generation and self._intent_token is not None and current!=self._intent_token:
                raise ValueError('native intent changed outside current generation')
            self._intent_token=current;self._intent_generation=self._generation
        else:self._intent_token=None;self._intent_generation=None
        self._intent_supported=supported

    def check_generation(self, generation):
        if generation is not None and generation != self._generation:
            raise SkillCancelled('obsolete skill generation')

    def dispatch(self, generation, send):
        """Fence the actual send against generation revocation, not only a precheck."""
        with self._lock:
            self.check_generation(generation)
            return send()

    def _drop(self):
        self._generation += 1
        sock, self._socket = self._socket, None
        self._intent_supported=False;self._intent_token=None;self._intent_generation=None
        self._movement_owner=None;self._movement_receipt=None
        if sock is not None:
            try:
                sock.close()
            except OSError:
                pass

    def close(self):
        with self._lock:
            self._drop()

    def request(self, payload: str, *, generation=None, timeout_limit=None, check=None) -> dict:
        # Bind unscoped commands before waiting on any lock, including subclass
        # transaction wrappers. A queued old command cannot inherit a new owner.
        # State remains a current observation; explicit worker reads stay fenced.
        entry_generation=self._generation if generation is None and payload!='state' else generation
        entry_epoch=self._input_epoch() if payload!='state' and self._input_epoch is not None else None
        def current_request():
            self.check_generation(entry_generation)
            if entry_epoch is not None:self._input_guard(payload,generation,epoch=entry_epoch)
            if check is not None:check()
        return self._request(payload, generation=generation,timeout_limit=timeout_limit,check=current_request)

    def take_vitals_frame(self, payload, *, generation, timeout_limit=.2, check=None):
        """Exact dedicated bounded image ingress; ordinary state limit unchanged."""
        import native_intent
        if (self.host not in ('127.0.0.1','::1') or self.port!=47777 or type(payload) is not dict
                or set(payload)!={'action','vitalsFrameContext','vitalsFrameOwnership','vitalsFrameOpenRequest','vitalsFrameRequestId'}
                or payload['action']!='vitals_frame_take'
                or not all(native_intent.valid_token(payload[k]) for k in payload if k!='action')):
            raise ValueError('invalid owned-Vitals frame pull')
        return self._request(json.dumps(payload,separators=(',',':')),generation=generation,
            max_bytes=6*1024*1024,strict_json=True,timeout_limit=timeout_limit,check=check)

    def take_chat_frame(self, context: str, request_id: str, *, generation=None) -> dict:
        """Explicit pull-only image route; the ordinary state ceiling is unchanged."""
        from local_vision_frames import _guid, MAX_WIRE_BYTES
        if self.host not in ('127.0.0.1', '::1') or self.port != 47777 or not _guid(context) or not _guid(request_id):
            raise ValueError('invalid local chat frame pull')
        payload=json.dumps({'action':'chat_frame_take','chatFrameContext':context,
                            'chatFrameRequestId':request_id},separators=(',',':'))
        return self._request(payload,generation=generation,max_bytes=MAX_WIRE_BYTES,strict_json=True)

    def take_actor_frame(self, context: str, request_id: str, *, generation=None) -> dict:
        """Explicit pull-only image route; the ordinary state ceiling is unchanged."""
        from actor_frame_source import _guid, MAX_WIRE_BYTES
        if self.host not in ('127.0.0.1', '::1') or self.port != 47777 or not _guid(context) or not _guid(request_id):
            raise ValueError('invalid local actor frame pull')
        payload=json.dumps({'action':'actor_frame_take','actorFrameContext':context,
                            'actorFrameRequestId':request_id},separators=(',',':'))
        return self._request(payload,generation=generation,max_bytes=MAX_WIRE_BYTES,strict_json=True)

    def take_last_seen_frame(self, context: str, request_id: str, *, generation=None,timeout_limit=.075) -> dict:
        """Dedicated historical source; no actor/chat packet conversion."""
        from local_vision_frames import _guid, MAX_WIRE_BYTES
        if self.host not in ('127.0.0.1','::1') or self.port != 47777 or not _guid(context) or not _guid(request_id):
            raise ValueError('invalid local last-seen frame pull')
        payload=json.dumps({'action':'last_seen_frame_take','lastSeenFrameContext':context,
            'lastSeenFrameRequestId':request_id},separators=(',',':'))
        return self._request(payload,generation=generation,max_bytes=MAX_WIRE_BYTES,strict_json=True,timeout_limit=timeout_limit)

    def _read_reply(self, max_bytes, remaining):
        # One serialized request has exactly one reply. Inspect each
        # fragment once, and never carry unsolicited bytes into the
        # next transaction. Reserve one byte for a split terminator.
        line = bytearray()
        while True:
            self._socket.settimeout(remaining())
            chunk = self._socket.recv(min(65536, max_bytes + 1 - len(line)))
            if not chunk:
                raise ConnectionError('bridge disconnected')
            end = chunk.find(b'\n')
            if end != -1:
                if end != len(chunk)-1 or len(line)+end > max_bytes:
                    raise ValueError('unexpected bridge reply bytes')
                line.extend(chunk[:end])
                break
            if len(line)+len(chunk) > max_bytes:
                raise ValueError('bridge response limit')
            line.extend(chunk)
        remaining()
        return line.decode('utf-8')

    def _request(self, payload: str, *, generation=None, max_bytes=MAX_BYTES, strict_json=False,timeout_limit=None,check=None) -> dict:
        if type(payload) is not str or '\n' in payload or '\r' in payload:
            raise ValueError('expected a single bridge command')
        with self._transaction(timeout_limit) as deadline:
            self.check_generation(generation)
            if check is not None:check()
            if self._input_guard is not None:self._input_guard(payload,generation)
            def remaining():
                value = deadline - time.monotonic()
                if value <= 0:
                    raise TimeoutError('bridge deadline')
                return value
            try:
                if self._socket is None:
                    self._socket = self._connect((self.host, self.port), timeout=remaining())
                self._socket.settimeout(remaining())
                # Construction/lock acquisition can outlive the caller's check.
                # Fence the actual send, including direct navigation requests.
                self.check_generation(generation)
                if check is not None:check()
                if self._input_guard is not None:self._input_guard(payload,generation)
                try:command=json.loads(payload)
                except (ValueError,TypeError):command=None
                remaining()
                if isinstance(command,dict) and command.get('action') in ('move','anonymous_investigation_move'):
                    # Sending may lose its ACK; retain release ownership then too.
                    self._movement_owner=self._generation
                    self._movement_receipt=({key:command[key] for key in
                        ('lastSeenFrameContext','lastSeenFrameId','lastSeenFrameRequestId') if key in command}
                        if command.get('action')=='anonymous_investigation_move' else None)
                    if self._movement_receipt is not None:self._movement_receipt['action']='anonymous_investigation_stop'
                self._socket.sendall(payload.encode('utf-8') + b'\n')
                line = self._read_reply(max_bytes, remaining)
                # Every peer response can affect authority or an action receipt.
                # Reject duplicate keys and all non-finite numbers before state
                # observation, handshake or result handling.
                from local_model_setup import strict_json as parse_strict_json
                result = parse_strict_json(line)
                remaining()
                if not isinstance(result, dict):
                    raise ValueError('bridge response shape')
                if self.owns_stop(command,generation):
                    # Keep ownership through parsing so a lost or refused stop
                    # is visible to the supervisor when the connection drops.
                    if self.require_stop_receipt and (result.get('ok') is not True
                            or result.get('parsedAction') != command['action']
                            or result.get('queued') is not True):
                        raise ValueError('movement release unconfirmed')
                    self._movement_owner=None;self._movement_receipt=None
                if payload=='state':
                    self._observe_intent(result)
                    if self._conversation_observer is not None:
                        self._conversation_observer(result)
                return result
            except (OSError, ValueError, UnicodeError, RecursionError):
                self._drop()
                raise RuntimeError('bridge request failed; outcome may be unknown') from None

    def state(self, *, generation=None,timeout_limit=None):
        return self.request('state', generation=generation,timeout_limit=timeout_limit)

    def stop(self, *, generation=None):
        return self.request('{"action":"stop"}', generation=generation)


class AsyncProposal:
    """At most one daemon inference worker; observation never waits for it."""
    def __init__(self):
        self._lock = threading.Lock()
        self._busy = False
        self._result = None

    @property
    def busy(self):
        with self._lock:
            return self._busy

    @property
    def occupied(self):
        with self._lock:return self._busy or self._result is not None

    @property
    def has_result(self):
        with self._lock:return self._result is not None

    def submit(self, context, kind: str, decide: Callable):
        context = copy.deepcopy(context)
        with self._lock:
            if self._busy or self._result is not None:
                return False
            self._busy = True
        def work():
            try:
                value, error = decide(), None
            except Exception:
                value, error = None, 'proposal-unavailable'
            with self._lock:
                self._result = (context, kind, value, error)
                self._busy = False
        threading.Thread(target=work, name='ehr-session-proposal', daemon=True).start()
        return True

    def take(self, current_context):
        with self._lock:
            result, self._result = self._result, None
        if result is None or result[0] != current_context:
            return None
        return result[1:]


class PriorityProposals:
    """At most two inference workers, with one slot for a new urgent phase.

    Obsolete work cannot be force-killed in Python. It is detached from results
    and still counts toward the bound until it returns. Gameplay keeps running.
    """
    PRIORITY = {'goal':0,'role':1,'meeting_role':1,'chat':2,'vote':3}
    def __init__(self):
        self.current=AsyncProposal();self.kind=None;self.retired=[]
    def _reap(self):self.retired=[job for job in self.retired if job.busy]
    def invalidate(self):
        self._reap()
        if self.current is not None and self.current.busy:self.retired.append(self.current)
        self.current=AsyncProposal() if len(self.retired)<2 else None
        self.kind=None
    @property
    def busy(self):
        self._reap()
        if self.current is None and len(self.retired)<2:self.current=AsyncProposal()
        return self.current is None or self.current.busy
    @property
    def occupied(self):
        self._reap()
        if self.current is None and len(self.retired)<2:self.current=AsyncProposal()
        return self.current is None or self.current.occupied

    @property
    def has_result(self):
        return self.current is not None and self.current.has_result

    def submit(self,context,kind,decide):
        self._reap()
        if (self.current is not None and self.current.busy and not self.retired
                and self.PRIORITY.get(kind,0)>self.PRIORITY.get(self.kind,0)):
            self.invalidate()
        if self.current is None and len(self.retired)<2:self.current=AsyncProposal()
        if self.current is None:return False
        accepted=self.current.submit(context,kind,decide)
        if accepted:self.kind=kind
        return accepted
    def take(self,context):return self.current.take(context) if self.current is not None else None
