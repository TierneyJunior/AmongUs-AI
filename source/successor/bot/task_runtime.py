"""Injected task-skill context and guarded task endpoint transport.

Standalone CLIs and the session supervisor use the same runtime. There are no
process-global socket patches. ContextVar bindings are local to each worker.
"""
from __future__ import annotations

from contextlib import contextmanager
from contextvars import ContextVar
import copy
import json
import socket
import time
import uuid

from execution_freshness import MAX_STATE_AGE_SECONDS, read_fresh_state
from bridge_compatibility import require_bridge
from map_profiles import require_profile
from session_io import SkillCancelled
from acceptance_session import emit, observer_from
from task_observation import normal_task_assignment, require_task_receipt
import fool_task_input

_ACTIVE = ContextVar('ehr_task_runtime', default=None)


class TaskConsoleUnavailable(SkillCancelled):
    """The focused HUD no longer offers the requested console before Use."""


class NoTaskPanel(Exception):
    """Observed no panel; destructive cleanup is an explicit local no-op."""


class TaskRuntime:
    def __init__(self, reader, *, task_index=None, initial=None, check=None, profile=None, dispatch=None, observer_factory=None, shields_resume=None, simon_resume=None, sweep_resume=None, sample_handoff=False):
        self.reader, self.check, self.profile = reader, check or (lambda: None), profile
        self.dispatch = dispatch or self._checked_send
        self.observer_factory = observer_factory
        self.initial = copy.deepcopy(initial if initial is not None else reader())
        self._prepared_input = None
        require_bridge(self.initial, "guarded_tasks")
        self.context = self._identity(self.initial)
        self.task_index = task_index
        self.task = self._task(self.initial)
        self.owned_panels = self._panels(self.initial.get("taskExecution"))
        self.use_request_id = None
        self.focused_click_result = None
        self.panel_issue = None
        self._panel_profile = None
        self.initial_panel_token = (self.initial.get("taskExecution") or {}).get("contextToken")
        self._sample_token = None
        self._sample_intent = None
        self._sample_step = self.task.get('step') if self.task else None
        self._sample_reopen = False
        self._sample_assignment = self._assignment(self.initial)
        self.sample_handoff_enabled = sample_handoff
        self._sample_opening = None
        self._sample_publications = {}
        self._sample_contract_seen = False
        self._sample_handoff_ready = False
        self._sample_ready = None
        self._sample_ready_receipt = None
        self._sample_ready_stage = None
        self._sample_sent_stages = set()
        self._sample_retired = False
        self._sample_deferred = None
        self._sample_deferred_consumed = False
        self._sample_last = self.initial
        self._sample_selection_sent = False
        self._sample_stage = None
        self._sample_completed = None
        self._sample_use_state = None
        self._scan_last = self.initial
        self._scan_intent = None
        self._scan_revoked = False
        self.scan_admitted = False
        self.scan_completed = None
        self._data_last = self.initial
        self._data_use_before = None
        self._data_intent = None
        self._data_consumed = False
        self._data_revoked = False
        self._data_ready = None
        self._data_panel_id = None
        self._data_panel_context = None
        self._data_prior_token = None
        self._data_round = (self.initial.get('role') or {}).get('roundContextToken')
        self._data_role = self._simon_role_identity(self.initial)
        self._shields_last = self.initial
        self._shields_intent = None
        self._shields_revoked = False
        self._shields_panel_token = None
        self._shields_panel_id = None
        self._shields_revision = None
        self._shields_handles = set()
        self._shields_ready = None
        self._shields_last_request_id = None
        self._shields_acknowledged = False
        self._shields_use_dispatched = False
        self._shields_use_acknowledged = False
        self._shields_unbound_panel = None  # Display only after an unsuccessful opening.
        self.shields_resume = copy.deepcopy(shields_resume)
        self._shields_resumed_from = None
        self._shields_interrupted = False
        self._simon_last = self.initial
        self._simon_intent = None
        self._simon_revoked = False
        self._simon_admission = None
        self.simon_resume = copy.deepcopy(simon_resume)
        self._simon_resume_grant = None
        self._simon_use_acknowledged = False
        self._simon_interrupted = False
        self._simon_closed_boundary = False
        self._simon_transport_uncertain = False
        self._simon_tracker = None
        self._simon_panel_context = None
        self._simon_owned_panel = None
        self._simon_role = self._simon_role_identity(self.initial)
        self._sweep_last = self.initial
        self._sweep_intent = None
        self._sweep_revoked = False
        self._sweep_admission = None
        self.sweep_resume = copy.deepcopy(sweep_resume)
        self._sweep_resume_grant = None
        self._sweep_use_acknowledged = False
        self._sweep_interrupted = False
        self._sweep_closed_boundary = False
        self._sweep_transport_uncertain = False
        self._sweep_tracker = None
        self._sweep_panel_context = None
        self._sweep_owned_panel = None
        self._sweep_role = self._sweep_role_identity(self.initial)
        original_check = self.check
        def check_interruption():
            try:
                return original_check()
            except SkillCancelled:
                if self.is_sweep:
                    self._sweep_interrupted = True
                    self.revoke_sweep()
                if self.is_simon:
                    self._simon_interrupted = True
                    self.revoke_simon()
                if self.is_shields:
                    self._shields_interrupted = True
                raise
        self.check = check_interruption

    @property
    def is_simon(self):
        return bool(self.task and self.task.get('taskType') == 'StartReactor')

    @staticmethod
    def _simon_role_identity(state):
        role = state.get('role') or {}
        return tuple(role.get(k) for k in ('roleName', 'roleId', 'roleClass', 'faction')) + (tuple(role.get('subRoles') or []),)

    def revoke_simon(self):
        self._simon_revoked = True
        if self._simon_tracker is not None:
            self._simon_tracker.ready = None

    def simon_state(self):
        """Fresh exact living-owner evidence, including immutable task assignment."""
        if not self.is_simon or self._simon_revoked:
            raise SkillCancelled('Simon attempt unavailable or revoked; never retry')
        try:
            self.check()
            def checked_reader():
                try:
                    value = self.reader()
                except SkillCancelled:
                    # read_coherent may see a meeting before the supervisor's
                    # latest snapshot. This is read-side lifecycle cancellation,
                    # distinct from a malformed receipt or uncertain transport.
                    self._simon_interrupted = True
                    raise
                self.check()
                return value
            current = read_fresh_state(self._simon_last, checked_reader)
            require_bridge(current, 'guarded_tasks')
            import simon_solver
            if simon_solver.resume_identity(current, self.task) is None:
                raise SkillCancelled('Simon physical role, round or assignment identity unavailable')
            if self.simon_resume is not None and simon_solver.resume_identity(current, self.task) != self.simon_resume['identity']:
                raise SkillCancelled('Simon resume physical role, round or assignment changed')
            if (self._identity(current) != self.context or self._assignment(current) != self._sample_assignment
                    or self._simon_role_identity(current) != self._simon_role):
                raise SkillCancelled('Simon lifecycle, role or task assignment changed')
            items = (current.get('tasks') or {}).get('items')
            if not isinstance(items, list) or any(not isinstance(t, dict) or type(t.get('index')) is not int
                    or type(t.get('instanceId')) is not int or not isinstance(t.get('taskType'), str) for t in items):
                raise SkillCancelled('Simon task assignment unavailable')
            task = self._task(current)
            if (not task or type(task.get('instanceId')) is not int
                    or any(task.get(k) != self.task.get(k) for k in ('index', 'instanceId', 'taskType'))
                    or type(self.task.get('step')) is not int or type(task.get('step')) is not int
                    or task['step'] not in (self.task['step'], self.task['step'] + 1)
                    or type(task.get('complete')) is not bool):
                raise SkillCancelled('Simon exact task identity or progress unavailable')
            previous_task = self._task(self._simon_last)
            if previous_task and (task['step'] < previous_task['step']
                    or previous_task.get('complete') is True and task['complete'] is not True):
                raise SkillCancelled('Simon own-task progress regressed; input cannot resume')
            role, player = current.get('role') or {}, current.get('self') or {}
            if (player.get('alive') is not True or player.get('disconnected') is True
                    or player.get('connected') is False or role.get('available') is not True
                    or role.get('localEligible') is not True or type(role.get('localPlayerId')) is not int
                    or role['localPlayerId'] != player.get('id')
                    or not isinstance(role.get('roundContextToken'), str) or not role['roundContextToken']
                    or role['roundContextToken'] != (self.initial.get('role') or {}).get('roundContextToken')):
                raise SkillCancelled('Simon living local owner or round unavailable')
            import native_intent
            intent = native_intent.token(current)
            if intent is None or self._simon_intent is not None and intent != self._simon_intent:
                raise SkillCancelled('Simon intent changed or unavailable')
            self._simon_intent = intent
            self._panels(current.get('taskExecution'))
            self._simon_last = copy.deepcopy(current)
            self.check()
            return current
        except Exception:
            self.revoke_simon()
            raise

    def simon_admit(self, status):
        import simon_solver
        try:
            simon_solver.validate_memory_task(status)
            self.simon_state()
            if (self.use_request_id is not None or not status['supported'] or status['active'] or status['pending']
                    or self._simon_resume_grant is None and (status['consumed'] or status.get('panelToken') is not None)):
                raise SkillCancelled('Simon fresh reviewed admission unavailable')
            self._simon_admission = copy.deepcopy(status)
            self._simon_tracker = simon_solver.ReceiptTracker(self._simon_resume_grant)
        except Exception:
            self.revoke_simon()
            raise

    def simon_resume_grant(self, status):
        import simon_solver
        current = self.simon_state()
        simon_solver.validate_memory_task(status, self.task)
        if self.simon_resume is None or self.simon_resume.get('noDispatch'):
            return False
        old = self.simon_resume['previous']
        pending = self.simon_resume.get('pending')
        if (not status['supported'] or status['canReopen'] is not True or status['phase'] != 'revoked'
                or status['active'] or status['pending'] or status['observedComplete'] or status['openingCount'] >= 3
                or status['openingRequestId'] != self.simon_resume['openingRequestId']
                or status['configDigest'] != self.simon_resume['configDigest']
                or status['observedTaskStep'] != self.task['step']
                or self._panels(current.get('taskExecution'))):
            return False
        if old is None:
            # ACK alone is insufficient: the native grant must identify this
            # exact synchronously owned opening even if cancellation prevented
            # Python from seeing its first rendered frame.
            prior = self.simon_resume.get('priorGrant')
            if not self._simon_unobserved_opening_matches(status, prior):
                return False
        else:
            if (status['openingCount'] != old['openingCount'] or status['panelToken'] != old['panelToken']
                    or status['panelId'] != old['panelId'] or status['epoch'] != old['epoch']):
                return False
            if pending is not None:
                if (status['revision'] != pending['revision'] + 1
                        or status['lastAcceptedHandle'] != pending['choices'][0]['handle'] or not status['consumed']):
                    return False
            elif (status['revision'] != old['revision'] or status['consumed'] is not old['consumed']
                    or status['lastAcceptedHandle'] != old['lastAcceptedHandle']):
                return False
        self._simon_resume_grant = copy.deepcopy(status)
        return True

    @staticmethod
    def _simon_unobserved_opening_matches(status, prior):
        return (status['accepted'] == 0 and status['stage'] in (0, 1)
            and status['openingCount'] == (1 if prior is None else prior['openingCount'] + 1)
            and status['revision'] == (0 if prior is None else prior['revision'])
            and status['consumed'] is (False if prior is None else prior['consumed'])
            and status['lastAcceptedHandle'] == (None if prior is None else prior['lastAcceptedHandle'])
            and (prior is None or status['epoch'] >= prior['epoch']
                and status['panelToken'] != prior['panelToken'] and status['panelId'] != prior['panelId']))

    def simon_observe(self, status, current=None):
        import simon_solver
        try:
            current = self.simon_state() if current is None else current
            if current != self._simon_last:
                raise SkillCancelled('Simon observation must use the current fresh runtime state')
            self.check()
            simon_solver.validate_memory_task(status, self.task, now_ms=int(time.time() * 1000))
            if (self._simon_revoked or self._simon_admission is None or self._simon_tracker is None
                    or status['configDigest'] != self._simon_admission['configDigest']
                    or status['openingRequestId'] != self.use_request_id):
                raise SkillCancelled('Simon reviewed input admission changed')
            execution = current.get('taskExecution') or {}
            opened = execution.get('lastUse') or {}
            panels = self._panels(execution)
            task = self._task(current)
            previously_owned = self._simon_owned_panel == (self.use_request_id, status['panelId'])
            opened_panels = self._panels(opened)
            exact_opening = (self.use_request_id is not None and opened.get('requestId') == self.use_request_id
                             and opened_panels == (status['panelId'],))
            if (self._simon_tracker.last is None and not self._simon_tracker.handles
                    and self._simon_tracker.pending is None and self._simon_use_acknowledged
                    and not self._simon_transport_uncertain and not panels
                    and opened.get('requestId') is None and not opened_panels
                    and status['phase'] == 'revoked' and status['canReopen'] is True
                    and self._simon_unobserved_opening_matches(status, self._simon_resume_grant)):
                # A synchronously recorded, request-bound opening can close
                # before the first EOF. This proves only an interruption; no
                # live panel ownership or input authorization is adopted here.
                self._simon_interrupted = True
                self._simon_closed_boundary = True
                raise SkillCancelled('Simon exact opening closed before first observation; fresh grant required')
            if panels == (status['panelId'],) and exact_opening:
                if self._simon_owned_panel is not None and self._simon_owned_panel != (self.use_request_id, status['panelId']):
                    raise SkillCancelled('Simon latched owned opening changed')
                self._simon_owned_panel = (self.use_request_id, status['panelId'])
            else:
                # Native TaskPanelOwnership clears lastUse when the panel closes.
                # That is read-only terminal evidence only after this worker has
                # synchronously verified its exact owned opening while it was live.
                last = self._simon_tracker.last
                task = self._task(current)
                cleared = opened.get('requestId') is None and not opened_panels
                if (panels or self._simon_owned_panel != (self.use_request_id, status['panelId'])
                        or self.use_request_id is None or not (cleared or exact_opening) or last is None
                        or any(status[k] != last[k] for k in ('panelId', 'panelToken', 'epoch'))
                        or not (task and task.get('complete') is True
                                or status['phase'] == 'revoked' and status['canReopen'] is True and not status['pending'])):
                    raise SkillCancelled('Simon exact worker-owned opening unavailable')
            if (status['phase'] == 'revoked' and status['canReopen'] is True and not status['pending']
                    and not panels and self._simon_tracker.last is not None
                    and status['panelToken'] == self._simon_tracker.last['panelToken']
                    and status['epoch'] == self._simon_tracker.last['epoch']):
                self._simon_interrupted = True
                self._simon_closed_boundary = True
                raise SkillCancelled('Simon native owned panel interruption; fresh opening grant required')
            if panels != (status['panelId'],):
                task = self._task(current)
                if panels or not task or task.get('complete') is not True:
                    raise SkillCancelled('Simon owned panel closed or was replaced')
            elif (self._simon_panel_context is not None
                    and execution.get('contextToken') != self._simon_panel_context
                    and not (previously_owned and task and task.get('complete') is True)):
                raise SkillCancelled('Simon panel was reopened or replaced')
            else:
                self._simon_panel_context = execution.get('contextToken')
            command = self._simon_tracker.observe(status, self.task)
            # A completed task only permits read-only native reconciliation.
            return None if task and task.get('complete') is True else command
        except Exception:
            self.revoke_simon()
            raise

    def acknowledge_simon(self, ack):
        try:
            if self._simon_revoked or self._simon_tracker is None:
                raise SkillCancelled('Simon revoked input cannot be acknowledged')
            self._simon_tracker.acknowledge(ack)
        except Exception:
            self._simon_transport_uncertain = True
            self.revoke_simon()
            raise

    @property
    def is_sweep(self):
        return bool(self.task and self.task.get('taskType') == 'CalibrateDistributor')

    @staticmethod
    def _sweep_role_identity(state):
        role = state.get('role') or {}
        return tuple(role.get(k) for k in ('roleName', 'roleId', 'roleClass', 'faction')) + (tuple(role.get('subRoles') or []),)

    def revoke_sweep(self):
        self._sweep_revoked = True
        if self._sweep_tracker is not None:
            self._sweep_tracker.ready = None

    def sweep_state(self):
        """Fresh exact living-owner evidence, including immutable task assignment."""
        if not self.is_sweep or self._sweep_revoked:
            raise SkillCancelled('Sweep attempt unavailable or revoked; never retry')
        try:
            self.check()
            def checked_reader():
                try:
                    value = self.reader()
                except SkillCancelled:
                    # read_coherent may see a meeting before the supervisor's
                    # latest snapshot. This is read-side lifecycle cancellation,
                    # distinct from a malformed receipt or uncertain transport.
                    self._sweep_interrupted = True
                    raise
                self.check()
                return value
            current = read_fresh_state(self._sweep_last, checked_reader)
            require_bridge(current, 'guarded_tasks')
            import sweep_solver
            if sweep_solver.resume_identity(current, self.task) is None:
                raise SkillCancelled('Sweep physical role, round or assignment identity unavailable')
            if self.sweep_resume is not None and sweep_solver.resume_identity(current, self.task) != self.sweep_resume['identity']:
                raise SkillCancelled('Sweep resume physical role, round or assignment changed')
            if (self._identity(current) != self.context or self._assignment(current) != self._sample_assignment
                    or self._sweep_role_identity(current) != self._sweep_role):
                raise SkillCancelled('Sweep lifecycle, role or task assignment changed')
            items = (current.get('tasks') or {}).get('items')
            if not isinstance(items, list) or any(not isinstance(t, dict) or type(t.get('index')) is not int
                    or type(t.get('instanceId')) is not int or not isinstance(t.get('taskType'), str) for t in items):
                raise SkillCancelled('Sweep task assignment unavailable')
            task = self._task(current)
            if (not task or type(task.get('instanceId')) is not int
                    or any(task.get(k) != self.task.get(k) for k in ('index', 'instanceId', 'taskType'))
                    or type(self.task.get('step')) is not int or type(task.get('step')) is not int
                    or task['step'] not in (self.task['step'], self.task['step'] + 1)
                    or type(task.get('complete')) is not bool):
                raise SkillCancelled('Sweep exact task identity or progress unavailable')
            previous_task = self._task(self._sweep_last)
            if previous_task and (task['step'] < previous_task['step']
                    or previous_task.get('complete') is True and task['complete'] is not True):
                raise SkillCancelled('Sweep own-task progress regressed; input cannot resume')
            role, player = current.get('role') or {}, current.get('self') or {}
            if (player.get('alive') is not True or player.get('disconnected') is True
                    or player.get('connected') is False or role.get('available') is not True
                    or role.get('localEligible') is not True or type(role.get('localPlayerId')) is not int
                    or role['localPlayerId'] != player.get('id')
                    or not isinstance(role.get('roundContextToken'), str) or not role['roundContextToken']
                    or role['roundContextToken'] != (self.initial.get('role') or {}).get('roundContextToken')):
                raise SkillCancelled('Sweep living local owner or round unavailable')
            import native_intent
            intent = native_intent.token(current)
            if intent is None or self._sweep_intent is not None and intent != self._sweep_intent:
                raise SkillCancelled('Sweep intent changed or unavailable')
            self._sweep_intent = intent
            self._panels(current.get('taskExecution'))
            self._sweep_last = copy.deepcopy(current)
            self.check()
            return current
        except Exception:
            self.revoke_sweep()
            raise

    def sweep_admit(self, status):
        import sweep_solver
        try:
            sweep_solver.validate_sweep_task(status)
            self.sweep_state()
            if (self.use_request_id is not None or not status['supported'] or status['active'] or status['pending'] or status['armed']
                    or self._sweep_resume_grant is None and (status['consumed'] or status['armCount'] != 0
                        or status['revision'] != 0 or status['epoch'] != 0 or status.get('panelToken') is not None)):
                raise SkillCancelled('Sweep fresh reviewed admission unavailable')
            self._sweep_admission = copy.deepcopy(status)
            self._sweep_tracker = sweep_solver.ReceiptTracker(self._sweep_resume_grant)
        except Exception:
            self.revoke_sweep()
            raise

    def sweep_resume_grant(self, status):
        import sweep_solver
        current = self.sweep_state()
        sweep_solver.validate_sweep_task(status, self.task)
        if self.sweep_resume is None or self.sweep_resume.get('noDispatch'):
            return False
        if (self._panels(current.get('taskExecution'))
                or not sweep_solver.matches_resume_grant(status, self.sweep_resume, self.task)):
            return False
        self._sweep_resume_grant = copy.deepcopy(status)
        return True

    @staticmethod
    def _sweep_unobserved_opening_matches(status, prior):
        import sweep_solver
        return sweep_solver.unobserved_opening_matches(status, prior)

    def sweep_observe(self, status, current=None):
        import sweep_solver
        try:
            current = self.sweep_state() if current is None else current
            if current != self._sweep_last:
                raise SkillCancelled('Sweep observation must use the current fresh runtime state')
            self.check()
            sweep_solver.validate_sweep_task(status, self.task, now_ms=int(time.time() * 1000))
            if (self._sweep_revoked or self._sweep_admission is None or self._sweep_tracker is None
                    or status['configDigest'] != self._sweep_admission['configDigest']
                    or status['openingRequestId'] != self.use_request_id):
                raise SkillCancelled('Sweep reviewed input admission changed')
            execution = current.get('taskExecution') or {}
            opened = execution.get('lastUse') or {}
            panels = self._panels(execution)
            task = self._task(current)
            previously_owned = self._sweep_owned_panel == (self.use_request_id, status['panelId'])
            opened_panels = self._panels(opened)
            exact_opening = (self.use_request_id is not None and opened.get('requestId') == self.use_request_id
                             and opened_panels == (status['panelId'],))
            if (self._sweep_tracker.last is None and not self._sweep_tracker.handles
                    and self._sweep_tracker.pending is None and self._sweep_use_acknowledged
                    and not self._sweep_transport_uncertain and not panels
                    and opened.get('requestId') is None and not opened_panels
                    and status['phase'] == 'revoked' and status['canReopen'] is True
                    and self._sweep_unobserved_opening_matches(status, self._sweep_resume_grant)):
                # A synchronously recorded, request-bound opening can close
                # before the first EOF. This proves only an interruption; no
                # live panel ownership or input authorization is adopted here.
                self._sweep_interrupted = True
                self._sweep_closed_boundary = True
                raise SkillCancelled('Sweep exact opening closed before first observation; fresh grant required')
            if panels == (status['panelId'],) and exact_opening:
                if self._sweep_owned_panel is not None and self._sweep_owned_panel != (self.use_request_id, status['panelId']):
                    raise SkillCancelled('Sweep latched owned opening changed')
                self._sweep_owned_panel = (self.use_request_id, status['panelId'])
            else:
                # Native TaskPanelOwnership clears lastUse when the panel closes.
                # That is read-only terminal evidence only after this worker has
                # synchronously verified its exact owned opening while it was live.
                last = self._sweep_tracker.last
                task = self._task(current)
                cleared = opened.get('requestId') is None and not opened_panels
                if (panels or self._sweep_owned_panel != (self.use_request_id, status['panelId'])
                        or self.use_request_id is None or not (cleared or exact_opening) or last is None
                        or any(status[k] != last[k] for k in ('panelId', 'panelToken', 'epoch'))
                        or not (task and task.get('complete') is True
                                or status['phase'] == 'revoked' and status['canReopen'] is True and not status['pending']
                                or sweep_solver.final_input_pending(self._sweep_tracker, status))):
                    raise SkillCancelled('Sweep exact worker-owned opening unavailable')
            if (status['phase'] == 'revoked' and status['canReopen'] is True and not status['pending']
                    and not panels and self._sweep_tracker.last is not None
                    and status['panelToken'] == self._sweep_tracker.last['panelToken']
                    and status['epoch'] == self._sweep_tracker.last['epoch']):
                self._sweep_interrupted = True
                self._sweep_closed_boundary = True
                raise SkillCancelled('Sweep native owned panel interruption; fresh opening grant required')
            if panels != (status['panelId'],):
                task = self._task(current)
                if panels or not task or not (task.get('complete') is True
                        or sweep_solver.final_input_pending(self._sweep_tracker, status)):
                    raise SkillCancelled('Sweep owned panel closed or was replaced')
            elif (self._sweep_panel_context is not None
                    and execution.get('contextToken') != self._sweep_panel_context
                    and not (previously_owned and task and task.get('complete') is True)):
                raise SkillCancelled('Sweep panel was reopened or replaced')
            else:
                self._sweep_panel_context = execution.get('contextToken')
            command = self._sweep_tracker.observe(status, self.task)
            # A completed task only permits read-only native reconciliation.
            return None if task and task.get('complete') is True else command
        except Exception:
            self.revoke_sweep()
            raise

    def acknowledge_sweep(self, ack):
        try:
            if self._sweep_revoked or self._sweep_tracker is None:
                raise SkillCancelled('Sweep revoked input cannot be acknowledged')
            self._sweep_tracker.acknowledge(ack)
        except Exception:
            self._sweep_transport_uncertain = True
            self.revoke_sweep()
            raise

    @property
    def is_shields(self):
        return bool(self.task and self.task.get('taskType') == 'PrimeShields')

    def revoke_shields(self):
        self._shields_revoked = True
        self._shields_ready = None

    def shields_state(self):
        """Current same-owner task evidence; UI disappearance is never progress."""
        if not self.is_shields or self._shields_revoked:
            raise SkillCancelled('Shields attempt unavailable or revoked; never retry')
        try:
            self.check()
            def checked_reader():
                value = self.reader()
                self.check()
                if isinstance(value, dict):
                    bridge, role, player, game = (value.get(key) or {} for key in ('bridge', 'role', 'self', 'game'))
                    if (isinstance(bridge.get('stateSession'), str) and bridge['stateSession']
                            and bridge['stateSession'] != self.context[0]
                            or isinstance(role.get('executionContextToken'), str) and role['executionContextToken']
                            and role['executionContextToken'] != self.context[3]
                            or type(player.get('alive')) is bool and player['alive'] != self.context[2]
                            or game.get('meeting') is True or game.get('started') is False):
                        self._shields_interrupted = True
                        raise SkillCancelled('Shields lifecycle interrupted; no stale input or receipt accepted')
                return value
            current = read_fresh_state(self._shields_last, checked_reader)
            self.check()
            require_bridge(current, 'shields_input')
            if self.shields_resume is not None:
                import shields_solver
                if shields_solver.resume_identity(current, self.task) != self.shields_resume.get('identity'):
                    raise SkillCancelled('Shields resume role, round, assignment or task identity changed')
            if self._identity(current) != self.context or self._assignment(current) != self._sample_assignment:
                raise SkillCancelled('Shields lifecycle or assignment changed')
            items = (current.get('tasks') or {}).get('items')
            if (not isinstance(items, list) or any(not isinstance(item, dict)
                    or type(item.get('index')) is not int or type(item.get('instanceId')) is not int
                    or not isinstance(item.get('taskType'), str) or not item['taskType'] for item in items)):
                raise SkillCancelled('Shields assignment identity unavailable')
            task = self._task(current)
            if (not task or type(task.get('instanceId')) is not int
                    or any(task.get(k) != self.task.get(k) for k in ('index', 'instanceId', 'taskType'))
                    or type(task.get('step')) is not int or type(task.get('complete')) is not bool
                    or type(self.task.get('step')) is not int
                    or task['step'] < self.task['step'] or task['step'] > self.task['step'] + 1):
                raise SkillCancelled('Shields exact task receipt unavailable or changed')
            role, player = current.get('role') or {}, current.get('self') or {}
            if (player.get('alive') is not True or player.get('disconnected') is True
                    or player.get('connected') is False or role.get('available') is not True
                    or role.get('localEligible') is not True or type(role.get('localPlayerId')) is not int
                    or role['localPlayerId'] != player.get('id')
                    or not isinstance(role.get('roundContextToken'), str) or not role['roundContextToken']
                    or role['roundContextToken'] != (self.initial.get('role') or {}).get('roundContextToken')):
                raise SkillCancelled('Shields living local role or round unavailable')
            import native_intent
            intent = native_intent.token(current)
            if intent is None or self._shields_intent is not None and intent != self._shields_intent:
                raise SkillCancelled('Shields native intent changed or unavailable')
            self._shields_intent = intent
            self._panels(current.get('taskExecution'))
            self._shields_last = copy.deepcopy(current)
            return current
        except Exception:
            self.revoke_shields()
            raise

    def shields_choice(self, status):
        """Arm one fresh native-visible handle, after exact prior-click evidence."""
        import shields_solver
        try:
            current = self.shields_state()
            command = shields_solver.click_request(status, self.task)
            execution = current.get('taskExecution') or {}
            opened = execution.get('lastUse') or {}
            if (self.use_request_id is None or opened.get('requestId') != self.use_request_id
                    or self._panels(opened) != (status['panelId'],)
                    or self._panels(execution) != (status['panelId'],)):
                raise SkillCancelled('Shields exact worker-owned panel unavailable')
            if self._shields_revision is None:
                if (status['consumed'] is not False or status['revision'] != 0
                        or status.get('lastRequestId') not in (None, '')):
                    raise SkillCancelled('Shields attempt already consumed; never adopt or retry')
                if (status.get('resumedFrom') != self._shields_resumed_from
                        or self._shields_resumed_from is not None and status['panelToken'] == self._shields_resumed_from):
                    raise SkillCancelled('Shields renewed panel does not match the exact resume grant')
                self._shields_panel_token = status['panelToken']
                self._shields_panel_id = status['panelId']
            elif (not self._shields_acknowledged or status['consumed'] is not True
                    or status.get('lastRequestId') != self._shields_last_request_id
                    or status['panelToken'] != self._shields_panel_token
                    or status['panelId'] != self._shields_panel_id
                    or status.get('resumedFrom') != self._shields_resumed_from
                    or status['revision'] != self._shields_revision + 1):
                raise SkillCancelled('Shields next handle lacks exact prior visible-change receipt')
            if command['choiceHandle'] in self._shields_handles:
                raise SkillCancelled('Shields handle already consumed; never retry')
            self._shields_ready = copy.deepcopy(command)
            return command
        except Exception:
            self.revoke_shields()
            raise

    def acknowledge_shields_use(self, ack):
        if (not isinstance(ack, dict) or ack.get('ok') is not True or ack.get('queued') != 'use_task'):
            self.revoke_shields()
            raise RuntimeError('Shields normal Use was not acknowledged; no retry of an uncertain opening.')
        self._shields_use_acknowledged = True

    def shields_resume_grant(self, status):
        """A positive native grant permits only a fresh owned opening, never a click."""
        import shields_solver
        current = self.shields_state()
        if self.shields_resume is None or self.shields_resume.get('noDispatch') is True:
            return False
        expected = self.shields_resume.get('panelToken')
        token = status.get('panelToken')
        if (type(status.get('version')) is not int or status['version'] != 1
                or status.get('supported') is not True or status.get('resumeAvailable') is not True
                or status.get('pending') is not False or status.get('observedComplete') is not False
                or type(status.get('observedTaskStep')) is not int
                or status['observedTaskStep'] != self.task.get('step')
                or not shields_solver.same_native_task(status, self.task)
                or status.get('phase') != 'revoked' or status.get('active') is not False
                or type(status.get('consumed')) is not bool or status['consumed'] is not self.shields_resume.get('consumed')
                or status.get('lastRequestId') != self.shields_resume.get('lastRequestId')
                or type(status.get('revision')) is not int or status['revision'] != self.shields_resume.get('revision')
                or type(status.get('panelId')) is not int or status['panelId'] == 0
                or self.shields_resume.get('panelId') is not None and status['panelId'] != self.shields_resume['panelId']
                or not isinstance(token, str) or not 0 < len(token) <= 256
                or expected is not None and token != expected
                or self._shields_resumed_from is not None and token != self._shields_resumed_from
                or self._panels(current.get('taskExecution'))):
            return False
        self._shields_resumed_from = token
        return True

    def acknowledge_shields(self, ack):
        if (self._shields_revoked or self._shields_last_request_id is None
                or not isinstance(ack, dict) or ack.get('ok') is not True
                or ack.get('queued') != 'shield_ui_click'):
            self.revoke_shields()
            raise RuntimeError('Shields dispatch outcome unverified; no automatic retry')
        self._shields_acknowledged = True

    @property
    def is_data(self):
        return bool(self.task and self.task.get('taskType') == 'UploadData')

    def data_state(self):
        """Fresh same-task receipts; panel loss, cancellation and reconnect are not success."""
        if not self.is_data or self._data_revoked:
            raise SkillCancelled('Data observation requires the current UploadData lease')
        try:
            self.check()
            current = read_fresh_state(self._data_last, self.reader)
            self.check()
            require_bridge(current, 'data_transfer_input')
            if (self._identity(current) != self.context or self._assignment(current) != self._sample_assignment
                    or (current.get('role') or {}).get('roundContextToken') != self._data_round
                    or self._simon_role_identity(current) != self._data_role):
                raise SkillCancelled('Data lifecycle, role, round or assignment changed')
            items = (current.get('tasks') or {}).get('items')
            if (not isinstance(items, list) or any(not isinstance(t, dict)
                    or type(t.get('index')) is not int or type(t.get('instanceId')) is not int
                    or not isinstance(t.get('taskType'), str) or not t['taskType'] for t in items)):
                raise SkillCancelled('Data exact assignment unavailable')
            task = self._task(current)
            if (not task or type(task.get('instanceId')) is not int
                    or any(task.get(k) != self.task.get(k) for k in ('index', 'instanceId', 'taskType'))
                    or type(task.get('step')) is not int or type(task.get('complete')) is not bool
                    or type(self.task.get('step')) is not int
                    or task['step'] < self.task['step'] or task['step'] > self.task['step'] + 1):
                raise SkillCancelled('Data exact task receipt unavailable or changed')
            import native_intent
            intent = native_intent.token(current)
            if intent is None or self._data_intent is not None and intent != self._data_intent:
                raise SkillCancelled('Data native intent changed or unavailable')
            player = current.get('self') or {}
            previous = self._task(self._data_last)
            if (player.get('alive') is not True or player.get('disconnected') is True
                    or player.get('connected') is False):
                raise SkillCancelled('Data living connected task owner required')
            if previous and (task['step'] < previous['step']
                    or previous.get('complete') is True and task['complete'] is not True):
                raise SkillCancelled('Data own-task progress regressed')
            self._data_intent = intent
            self._data_last = copy.deepcopy(current)
            return current
        except Exception:
            self._data_revoked = True
            raise

    def data_panel_after_use(self):
        """Wait only on the unchanged empty console snapshot preceding this Use."""
        current = self.data_state()
        try:
            before = self._data_use_before
            execution = current.get('taskExecution') or {}
            panels = self._panels(execution)
            opened = execution.get('lastUse')
            task = self._task(current)
            if (not self.use_request_id or self._data_consumed or not before
                    or task['step'] != self.task['step'] or task['complete'] is not False
                    or type(execution.get('version')) is not int or execution['version'] != 1
                    or not before.get('lifecycleToken')
                    or execution.get('lifecycleToken') != before['lifecycleToken']
                    or not isinstance(opened, dict)):
                raise SkillCancelled('Data opening lifecycle, Use or stage changed')
            if not panels:
                if (execution.get('contextToken') != before['contextToken']
                        or opened != before.get('lastUse') or self._panels(opened)
                        or opened.get('requestId') is not None):
                    raise SkillCancelled('Data Use changed without establishing ownership')
                return False
            if (len(panels) != 1 or opened.get('requestId') != self.use_request_id
                    or self._panels(opened) != panels):
                raise SkillCancelled('Data opening panel is not owned by this Use')
            return True
        except Exception:
            self._data_revoked = True
            raise

    @staticmethod
    def _data_status_fresh(status):
        observed = status.get('observedAtUnixMs')
        if (type(observed) is not int or observed <= 0
                or not -.5 <= time.time() - observed / 1000.0 <= MAX_STATE_AGE_SECONDS):
            raise SkillCancelled('Data native opening status is stale or malformed')

    def _data_origin(self, status, current, *, prior):
        """Match native immutable origin to this worker's fresh own context.

        Native lifecycle binds local/ship/round/role; the full assignment and
        connection owner are matched separately. Old intent is permissible
        only for the read-only prior-stage case, never for a ready choice.
        """
        self._data_status_fresh(status)
        origin = status.get('origin')
        task = self._task(current)
        role = current.get('role') or {}
        intent = (current.get('bridge') or {}).get('intentContextToken')
        execution = current.get('taskExecution') or {}
        assignment = ';'.join(f"{t['index']}:{t['instanceId']}:{t['taskType']}"
                              for t in current['tasks']['items'])
        if (not isinstance(origin, dict) or type(origin.get('startStep')) is not int
                or origin['startStep'] < 0 or type(origin.get('owner')) is not int or origin['owner'] <= 0
                or any(not isinstance(origin.get(k), str) or not origin[k]
                       for k in ('generation', 'lifecycle', 'intentToken', 'round', 'assignment'))
                or origin['generation'] != status.get('observationGeneration')
                or origin['lifecycle'] != role.get('executionContextToken')
                or origin['round'] != role.get('roundContextToken')
                or origin['assignment'] != assignment
                or execution.get('lifecycleToken') != f"{origin['lifecycle']}:{origin['owner']}:{intent}"
                or origin['startStep'] != task['step'] - int(prior)
                or not prior and origin['intentToken'] != intent):
            raise SkillCancelled('Data immutable origin or current owner is unverified')
        return origin

    def data_opening_observation(self, status, current):
        """Return True only for proven old-stage wait; never rearm any input."""
        try:
            self._data_status_fresh(status)
            task = self._task(current)
            if (self._data_consumed or self._data_revoked or self.use_request_id is None
                    or task['step'] != self.task['step'] or task['complete'] is not False):
                raise SkillCancelled('Data current opening stage consumed, revoked or changed')
            terminal = status.get('phase') in ('revoked', 'outcome-unknown', 'awaiting-task-progress', 'completed', 'progressed')
            if not terminal and status.get('consumed') is not True:
                return False
            self._data_origin(status, current, prior=True)
            if (status.get('priorStageWait') is not True or status.get('consumed') is not True
                    or status.get('phase') not in ('progressed', 'revoked')
                    or status.get('phase') == 'revoked' and status.get('reason') != 'prior-stage-intent-rotated'
                    or status.get('active') is not False or status.get('panelId') is not None
                    or status.get('observedComplete') is not False or status.get('choices') != []
                    or status.get('taskType') != 'UploadData'
                    or any(type(status.get(k)) is not int or status[k] != task[f]
                           for k, f in (('taskIndex', 'index'), ('taskInstanceId', 'instanceId'), ('observedTaskStep', 'step')))
                    or not isinstance(status.get('panelToken'), str) or not 0 < len(status['panelToken']) <= 256
                    or self._data_prior_token is not None and self._data_prior_token != status['panelToken']):
                raise SkillCancelled('Data revoked or consumed opening is not a proven prior stage')
            self._data_prior_token = status['panelToken']
            return True
        except Exception:
            self._data_revoked = True
            raise

    def arm_data(self, status, current):
        """Correlate a fresh ready choice with this exact worker's normal Use."""
        try:
            if self._data_consumed or self._data_revoked or self.use_request_id is None:
                raise SkillCancelled('Data current attempt consumed, revoked or missing Use')
            self._data_origin(status, current, prior=False)
            execution = current.get('taskExecution') or {}
            opened = execution.get('lastUse')
            panel = status.get('panelId')
            if (type(panel) is not int or self._panels(execution) != (panel,)
                    or not isinstance(opened, dict) or opened.get('requestId') != self.use_request_id
                    or self._panels(opened) != (panel,)
                    or status.get('observedComplete') is not False or status.get('priorStageWait') is not False
                    or status.get('panelToken') == self._data_prior_token):
                raise SkillCancelled('Data ready panel ownership or new-stage receipt is unverified')
            import data_solver
            self._data_ready = data_solver.transfer_request(status, self.task)
            self._data_panel_id = panel
            self._data_panel_context = execution.get('contextToken')
        except Exception:
            self._data_revoked = True
            raise

    @property
    def is_scan(self):
        return bool(self.task and self.task.get('taskType') == 'SubmitScan')

    def require_scan_context(self, state):
        """Check focused scan identity on the worker, final send and supervisor."""
        from wire_protocol import require_protocol
        import native_intent
        require_protocol(state, 'scan_observation')
        require_bridge(state, 'scan_observation')
        task = self._task(state)
        own, role = state.get('self'), state.get('role')
        if (not isinstance(own, dict) or not isinstance(role, dict) or not task
                or self._identity(state) != self.context
                or self._input_assignment(state) != self._sample_assignment
                or role.get('roundContextToken') != self.initial['role'].get('roundContextToken')
                or type(role.get('localPlayerId')) is not int or role['localPlayerId'] != own.get('id')
                or own.get('alive') is not True or own.get('connected') is not True
                or own.get('disconnected', False) is not False or role.get('localEligible') is not True
                or role.get('available') is not True or self._scan_intent is None
                or native_intent.token(state) != self._scan_intent
                or type(state['bridge'].get('stateSequence')) is not int
                or type(task.get('maxStep')) is not int or task['maxStep'] != 1
                or type(task.get('step')) is not int or task['step'] not in (0, 1)
                or task.get('complete') is not (task['step'] == 1)):
            raise SkillCancelled('Scan context or own step is unverified.')

    def scan_state(self):
        """Fresh read-only scan observation, bound after worker intent rotation.

        CanMove is deliberately not a gate: the ordinary scanner walk owns it.
        Every observation advances the freshness baseline, including completion.
        """
        if not self.is_scan:
            raise SkillCancelled('scan observation requires SubmitScan')
        if self._scan_revoked:
            raise SkillCancelled('scan attempt was revoked; never retry')
        try:
            self.check()
            current = read_fresh_state(self._scan_last, self.reader)
            self.check()
            require_bridge(current, 'guarded_tasks')
            require_bridge(current, 'scan_observation')
            if self._identity(current) != self.context:
                raise SkillCancelled('scan lifecycle changed')
            items = (current.get('tasks') or {}).get('items')
            if (not isinstance(items, list) or any(not isinstance(item, dict)
                    or type(item.get('index')) is not int or type(item.get('instanceId')) is not int
                    or not isinstance(item.get('taskType'), str) or not item['taskType'] for item in items)):
                raise SkillCancelled('scan assignment identity unavailable')
            if self._assignment(current) != self._sample_assignment:
                raise SkillCancelled('scan assignment changed')
            task = self._task(current)
            if (not task or type(task.get('instanceId')) is not int
                    or any(task.get(key) != self.task.get(key) for key in ('index', 'instanceId', 'taskType'))):
                raise SkillCancelled('scan task changed; completion is unverified')
            role, player = current.get('role') or {}, current.get('self') or {}
            if (player.get('alive') is not True or player.get('disconnected') is True
                    or player.get('connected') is False or role.get('available') is not True
                    or role.get('localEligible') is not True or type(role.get('localPlayerId')) is not int
                    or role.get('localPlayerId') != player.get('id')):
                raise SkillCancelled('scan local role is unavailable or disallowed')
            if (not isinstance(role.get('roundContextToken'), str) or not role['roundContextToken']
                    or role['roundContextToken'] != (self.initial.get('role') or {}).get('roundContextToken')):
                raise SkillCancelled('scan round changed or unavailable')
            import native_intent
            intent = native_intent.token(current)
            if intent is None:
                raise SkillCancelled('scan current intent unavailable')
            if self._scan_intent is not None and intent != self._scan_intent:
                raise SkillCancelled('scan intent changed')
            self._scan_intent = intent
            if ('protocol' in self.initial['bridge']) != ('protocol' in current['bridge']):
                raise SkillCancelled('Scan protocol changed.')
            if 'protocol' in self.initial['bridge']:
                self.require_scan_context(current)
            self._panels(current.get('taskExecution'))
            self._scan_last = copy.deepcopy(current)
            return current
        except Exception:
            self._scan_revoked = True
            raise

    @staticmethod
    def _assignment(state):
        items = (state.get('tasks') or {}).get('items')
        if not isinstance(items, list):
            return None
        return tuple((t.get('index'), t.get('instanceId'), t.get('taskType'))
                     for t in items if isinstance(t, dict))

    def adopt_sample_processing(self, task, click):
        """Adopt only coherent native visible-stage and own-task receipts.

        A one-tick cross-endpoint mismatch is a wait, never permission to act.
        No other task, command or lifecycle gets a stage exception.
        """
        self.check()
        if not self.task or self.task.get('taskType') != 'InspectSample':
            raise SkillCancelled('sample receipt requires InspectSample')
        if (not isinstance(task, dict) or not isinstance(click, dict)
                or any(task.get(k) != self.task.get(k) for k in ('index', 'instanceId', 'taskType'))
                or click.get('taskIndex') != task.get('index')
                or click.get('taskInstanceId') != task.get('instanceId')
                or click.get('taskType') != 'InspectSample'
                or type(click.get('version')) is not int or click['version'] != 1
                or type(click.get('observedTaskStep')) is not int
                or type(task.get('step')) is not int or task.get('complete') is not False
                or click['observedTaskStep'] != task['step']):
            raise SkillCancelled('sample receipt identity changed')
        stage = click.get('sampleStage')
        valid = {'processing': 'processing', 'selection': 'ready', 'submitted': 'awaiting-task-progress'}
        if (stage not in valid or click.get('phase') != valid[stage]
                or type(click.get('panelOpen')) is not bool
                or (not click['panelOpen'] and stage not in ('processing', 'submitted'))):
            raise SkillCancelled('sample processing receipt unavailable')
        token = click.get('panelToken')
        if not isinstance(token, str) or not 0 < len(token) <= 256:
            raise SkillCancelled('sample attempt identity unavailable')
        if self._sample_token is not None and token != self._sample_token:
            raise SkillCancelled('sample attempt identity changed')
        if (type(self._sample_step) is not int or task['step'] < self._sample_step
                or task['step'] > self._sample_step + 1):
            raise SkillCancelled('sample stage changed unexpectedly')
        current = read_fresh_state(self.initial, self.reader)
        self.check()
        require_bridge(current, 'guarded_tasks')
        if self._identity(current) != self.context or self._assignment(current) != self._sample_assignment:
            raise SkillCancelled('sample lifecycle or assignment changed')
        observed = self._task(current)
        if (not observed or any(observed.get(k) != self.task.get(k) for k in ('index', 'instanceId', 'taskType'))
                or observed.get('complete') is not False or type(observed.get('step')) is not int):
            raise SkillCancelled('sample task receipt changed')
        if observed['step'] != task['step']:
            if abs(observed['step'] - task['step']) == 1:
                return False
            raise SkillCancelled('sample stage changed unexpectedly')
        intent = (current.get('bridge') or {}).get('intentContextToken')
        if not isinstance(intent, str) or not intent:
            raise SkillCancelled('sample intent unavailable')
        if self._sample_intent is not None and intent != self._sample_intent:
            raise SkillCancelled('sample intent changed')
        panels = self._panels(current.get('taskExecution'))
        if bool(panels) != click['panelOpen']:
            return False
        self._sample_token, self._sample_intent, self._sample_step = token, intent, task['step']
        self._sample_stage = stage
        self._sample_reopen = stage == 'processing' and not panels
        return True

    @property
    def is_sample(self):
        return bool(self.task and self.task.get('taskType') == 'InspectSample')

    def observe_sample_handoff(self, click):
        """Capture this worker's native opening, or retire on its later absence.

        Missing v1 on an older endpoint cannot grant a handoff. Once advertised,
        a malformed/changed origin cannot be downgraded into legacy authority.
        """
        if not self.is_sample or not self.sample_handoff_enabled:
            return None
        self.check_current()
        self._sample_handoff_ready = False
        self._sample_ready = self._sample_ready_receipt = self._sample_ready_stage = None
        receipt = click.get('sampleHandoff')
        if receipt is None:
            if self._sample_contract_seen and click.get('phase') == 'ready':
                raise SkillCancelled('Sample ready provenance disappeared')
            return None
        import sample_handoff
        self._sample_contract_seen = True
        sample_handoff.validate(receipt)
        if (type(click.get('version')) is not int or click['version'] != 1
                or any(type(click.get(k)) is not type(self.task.get(f)) or click[k] != self.task[f]
                       for k, f in (('taskIndex', 'index'), ('taskInstanceId', 'instanceId'), ('taskType', 'taskType')))
                or receipt['attemptToken'] != click.get('panelToken')
                or receipt['panelOpen'] is not click.get('panelOpen')
                or receipt['observedTaskStep'] != click.get('observedTaskStep')
                or receipt['openingRequestId'] != self.use_request_id
                or receipt['startStep'] != self.task['step']):
            raise SkillCancelled('Sample opening does not belong to this worker')
        publication = receipt['publicationId']
        old = self._sample_publications.get(publication)
        if old is not None and old != receipt:
            raise SkillCancelled('Sample publication identity was rebound')
        current = read_fresh_state(self._sample_last, self.reader)
        self.check_current()
        if self._identity(current) != self.context:
            raise SkillCancelled('Sample handoff lifecycle changed')
        self._sample_last = copy.deepcopy(current)
        panels = [receipt['openedPanelId']] if receipt['panelOpen'] else []
        if not sample_handoff.state_agrees(receipt, current, self.task, self.initial, panels=panels):
            return None
        self._sample_publications[publication] = copy.deepcopy(receipt)
        # Keep the observation cache bounded; it is not an execution authority.
        if len(self._sample_publications) > 4:
            del self._sample_publications[next(iter(self._sample_publications))]
        if receipt['panelOpen']:
            opening = (current.get('taskExecution') or {}).get('lastUse')
            if (not isinstance(opening, dict) or opening.get('requestId') != self.use_request_id
                    or self._panels(opening) != (receipt['openedPanelId'],)):
                raise SkillCancelled('Sample positive opening ownership unavailable')
            if self._sample_opening is not None and sample_handoff.origin(self._sample_opening) != sample_handoff.origin(receipt):
                raise SkillCancelled('Sample immutable opening changed')
            if self._sample_opening is None:
                self._sample_opening = copy.deepcopy(receipt)
            self._sample_handoff_ready = True
            if click.get('phase') == 'ready':
                stage, choices = click.get('sampleStage'), click.get('choices')
                if (stage not in ('start', 'selection') or not isinstance(choices, list) or len(choices) != 1
                        or not isinstance(choices[0], dict)
                        or not isinstance(choices[0].get('handle'), str) or not 0 < len(choices[0]['handle']) <= 256
                        or choices[0].get('label') != ('start' if stage == 'start' else 'select-visible-tube')):
                    raise SkillCancelled('Sample exact visible choice unavailable')
                if stage not in self._sample_sent_stages:
                    self._sample_ready = dict(action='task_ui_click', taskIndex=self.task_index,
                        panelToken=click['panelToken'], choiceHandle=choices[0]['handle'])
                    self._sample_ready_receipt = copy.deepcopy(receipt)
                    self._sample_ready_stage = stage
            return None
        if (click.get('phase') != 'processing' or click.get('sampleStage') != 'processing'
                or click.get('choices') != [] or self._sample_selection_sent
                or self._sample_opening is None):
            return None
        opened = self._sample_opening
        if (sample_handoff.origin(opened) != sample_handoff.origin(receipt)
                or publication == opened['publicationId']
                or receipt['observedAtUnixMs'] < opened['observedAtUnixMs']):
            raise SkillCancelled('Sample closed processing does not match its immutable opening')
        # Retire before publishing the result. Even a shallow cleanup copy or
        # previously prepared payload cannot regain this runtime's input path.
        self._sample_retired = True
        self._sample_reopen = False
        self.owned_panels = ()
        self._sample_deferred = dict(outcome='sample-closed-processing',
            receipt=copy.deepcopy(receipt), stateSequence=current['bridge']['stateSequence'])
        return copy.deepcopy(self._sample_deferred)

    def sample_completion(self):
        if not self.is_sample or not self.sample_handoff_enabled:
            return
        self.check_current()
        if not self._sample_selection_sent:
            raise SkillCancelled('Sample completion lacks this worker verified selection')
        current = read_fresh_state(self._sample_last, self.reader)
        self.check_current()
        if not self._sample_completion_context(current):
            raise SkillCancelled('Sample completion original context changed')
        self._sample_completed = copy.deepcopy(current)

    def _sample_context_unchanged(self, current):
        import sample_handoff
        self.check()
        player, role, bridge = (current.get(k) or {} for k in ('self', 'role', 'bridge'))
        opening = self._sample_opening
        owner_agrees = (not self._sample_contract_seen or (opening is not None
            and (current.get('taskExecution') or {}).get('lifecycleToken')
                == f"{opening['roleToken']}:{opening['owner']}:{opening['intentToken']}"))
        game = current.get('game') or {}
        return (owner_agrees and current.get('ready') is True
            and game.get('started') is True and game.get('meeting') is False
            and self._identity(current) == self.context
            and self._simon_role_identity(current) == self._simon_role_identity(self.initial)
            and sample_handoff.assignment(current) == sample_handoff.assignment(self.initial)
            and player.get('alive') is True and player.get('disconnected') is not True
            and player.get('connected') is not False and role.get('available') is True
            and role.get('localEligible') is True and type(role.get('localPlayerId')) is int
            and role['localPlayerId'] == player.get('id')
            and role.get('roundContextToken') == (self.initial.get('role') or {}).get('roundContextToken')
            and bridge.get('intentContextToken') == self._sample_intent)

    def _sample_completion_context(self, current):
        task = self._task(current)
        return (self._sample_context_unchanged(current)
            and task is not None and all(task.get(k) == self.task.get(k) for k in ('index', 'instanceId', 'taskType'))
            and task.get('complete') is True and type(task.get('step')) is int
            and task['step'] in (self._sample_step, self._sample_step + 1))

    def _sample_prelaunch_publication(self, current, proof_sequence):
        """Recognize only known pre-rotation parent lag, never a new authority."""
        if self._sample_use_state is None:
            return False
        import sample_handoff
        original_bridge = self.initial.get('bridge') or {}
        use_bridge = self._sample_use_state.get('bridge') or {}
        bridge = current.get('bridge') or {}
        sequences = (original_bridge.get('stateSequence'), bridge.get('stateSequence'),
                     use_bridge.get('stateSequence'), proof_sequence)
        if (any(type(s) is not int for s in sequences)
                or not 0 < sequences[0] <= sequences[1] < sequences[2] <= sequences[3]
                or original_bridge.get('intentContextToken') == use_bridge.get('intentContextToken')
                or bridge.get('intentContextToken') != original_bridge.get('intentContextToken')
                or self._identity(current) != self.context
                or sample_handoff.assignment(current) != sample_handoff.assignment(self.initial)
                or self._simon_role_identity(current) != self._simon_role_identity(self.initial)):
            return False
        task = self._task(current)
        player, role, game = (current.get(k) or {} for k in ('self', 'role', 'game'))
        execution, initial_execution = (s.get('taskExecution') or {} for s in (current, self.initial))
        stamp = bridge.get('stateObservedAtUnixMs')
        return (type(stamp) is int and -.5 <= time.time() - stamp / 1000 <= MAX_STATE_AGE_SECONDS
            and current.get('ready') is True and game.get('started') is True and game.get('meeting') is False
            and player.get('alive') is True and player.get('disconnected') is not True
            and player.get('connected') is not False and role.get('available') is True
            and role.get('localEligible') is True and type(role.get('localPlayerId')) is int
            and role['localPlayerId'] == player.get('id')
            and role.get('roundContextToken') == (self.initial.get('role') or {}).get('roundContextToken')
            and task is not None and type(task.get('step')) is int
            and task['step'] == self.task['step'] and task.get('complete') is False
            and self._panels(execution) == self._panels(initial_execution) == ()
            and isinstance(initial_execution.get('lifecycleToken'), str)
            and execution.get('lifecycleToken') == initial_execution['lifecycleToken']
            and execution.get('lastUse') == initial_execution.get('lastUse'))

    def sample_completion_disposition(self, current):
        """Parent lag is a bounded wait, never failure, replay or old credit."""
        try:
            completed = self._sample_completed
            if completed is None:
                return 'rejected'
            self.check()
            for state in (completed, current):
                bridge = state.get('bridge') or {}
                stamp, sequence = bridge.get('stateObservedAtUnixMs'), bridge.get('stateSequence')
                if (type(stamp) is not int or type(sequence) is not int or sequence <= 0
                        or not -.5 <= time.time() - stamp / 1000 <= MAX_STATE_AGE_SECONDS):
                    return 'rejected'
            if self._sample_prelaunch_publication(current, completed['bridge']['stateSequence']):
                return 'wait'
            if not self._sample_context_unchanged(current):
                return 'rejected'
            task, verified = self._task(current), self._task(completed)
            if (task is None or type(task.get('complete')) is not bool
                    or type(task.get('step')) is not int
                    or not self.task['step'] <= task['step'] <= verified['step']):
                return 'rejected'
            if current['bridge']['stateSequence'] < completed['bridge']['stateSequence']:
                return 'wait'
            return 'accepted' if task['step'] == verified['step'] and self._sample_completion_context(current) else 'rejected'
        except (SkillCancelled, RuntimeError, ValueError, KeyError, TypeError):
            return 'rejected'

    def sample_worker_progress(self, current):
        return self.sample_completion_disposition(current) == 'accepted'

    def sample_handoff_disposition(self, value, current):
        """One-shot Session consumption; only older publication lag can wait."""
        if (not self._sample_retired or self._sample_deferred_consumed
                or value != self._sample_deferred or not isinstance(value, dict)):
            return 'rejected'
        def reject():
            self._sample_deferred_consumed = True
            return 'rejected'
        try:
            self.check()
            import sample_handoff
            sample_handoff.validate(value['receipt'])
            if self._sample_prelaunch_publication(current, value['stateSequence']):
                return 'wait'
            if self._identity(current) != self.context:
                return reject()
            agrees = sample_handoff.state_agrees(value['receipt'], current, self.task, self.initial, panels=[])
            if current['bridge']['stateSequence'] < value['stateSequence']:
                return 'wait'
            # A newer contradictory panel/step is an interruption, not endpoint
            # lag. It permanently rejects this receipt even if absence returns.
            return 'accepted' if agrees else reject()
        except (SkillCancelled, RuntimeError, ValueError, KeyError, TypeError):
            return reject()

    @staticmethod
    def _panels(execution):
        panels = execution.get("panelIds") if isinstance(execution, dict) else None
        if not isinstance(panels, list) or any(type(item) is not int for item in panels):
            raise SkillCancelled("panel identity metadata unavailable")
        return tuple(sorted(panels))

    def _checked_send(self, send):
        self.check()
        return send()

    def _identity(self, state):
        # Explicit synthetic/future adapter injection; production defaults remain registry-only.
        profile = require_profile(state, self.profile)
        bridge, player, game, role = (state.get(key) for key in ('bridge','self','game','role'))
        if not all(isinstance(value, dict) for value in (bridge, player, game, role)):
            raise SkillCancelled("task context metadata unavailable")
        if state.get('ready') is not True or not game.get('started') or game.get('meeting'):
            raise SkillCancelled('task phase ended')
        if (not isinstance(bridge.get("stateSession"), str) or not bridge["stateSession"]
                or not isinstance(role.get("executionContextToken"), str) or not role["executionContextToken"]
                or type(player.get("id")) is not int or type(player.get("alive")) is not bool):
            raise SkillCancelled("task lifecycle metadata unavailable")
        return (bridge.get('stateSession'), player.get('id'), player.get('alive'),
                role.get('executionContextToken'), tuple(profile.identity.values()))

    def _task(self, state):
        if self.task_index is None:
            return None
        tasks = state.get("tasks")
        items = tasks.get("items") if isinstance(tasks, dict) else None
        if not isinstance(items, list):
            raise SkillCancelled("task list unavailable")
        matches = [item for item in items if isinstance(item, dict)
                   and type(item.get("index")) is int and item["index"] == self.task_index]
        if len(matches) > 1:
            raise SkillCancelled('task index is ambiguous')
        return matches[0] if matches else None

    def check_current(self):
        if self._sample_retired:
            raise SkillCancelled('Sample runtime retired after closed-processing handoff')
        self.check()

    def payload(self, command):
        self.check_current()
        self._prepared_input = None
        action = command if isinstance(command, str) else command.get('action')
        close = isinstance(action, str) and str.casefold(action) in ('close_minigame','close_data')
        # Construction/read-only status does not grant gameplay authority. A
        # runtime created while dead cannot become a living-input fallback.
        if not close:
            self._require_living_input(self.initial)
            self._input_assignment(self.initial)
        if self.is_sample and action in ('close_minigame', 'close_data'):
            raise SkillCancelled('Sample automatic close is unavailable; normal closure or human cleanup required')
        if self.is_sweep:
            if action not in ('use_task', 'sweep_ui_arm'):
                self.revoke_sweep()
                raise SkillCancelled('Sweep permits only owned Use and observed input; no automatic close')
            if action == 'use_task' and (self.use_request_id is not None or self._sweep_admission is None
                    or not isinstance(command, dict) or type(command.get('taskIndex')) is not int
                    or command['taskIndex'] != self.task_index):
                self.revoke_sweep()
                raise SkillCancelled('Sweep requires one admitted exact targeted Use')
            sweep = self.sweep_state()
        if self.is_simon:
            if action not in ('use_task', 'memory_ui_click'):
                self.revoke_simon()
                raise SkillCancelled('Simon permits only owned Use and observed input; no automatic close')
            if action == 'use_task' and (self.use_request_id is not None or self._simon_admission is None
                    or not isinstance(command, dict) or type(command.get('taskIndex')) is not int
                    or command['taskIndex'] != self.task_index):
                self.revoke_simon()
                raise SkillCancelled('Simon requires one admitted exact targeted Use')
            simon = self.simon_state()
        if self.is_shields:
            if action in ('close_data', 'close_minigame', 'close_shields'):
                raise SkillCancelled('Shields automatic close is unavailable; normal closure or human cleanup required')
            if action not in ('use_task', 'shield_ui_click'):
                raise SkillCancelled('Shields permits only exact normal Use and verified shield UI input')
            if action == 'use_task':
                if self.use_request_id is not None:
                    raise SkillCancelled('Shields Use already consumed; never retry')
                if (not isinstance(command, dict) or type(command.get('taskIndex')) is not int
                        or command['taskIndex'] != self.task_index):
                    raise SkillCancelled('Shields requires exact targeted Use')
            shields = self.shields_state()
        if self.is_data:
            if action in ('close_data', 'close_minigame'):
                raise SkillCancelled('Data automatic close is unavailable; normal closure or human cleanup required')
            if action == 'use_task' and self.use_request_id is not None:
                raise SkillCancelled('Data Use already consumed; never retry')
            if action in ('use_task', 'solve_data'):
                data = self.data_state()
        if self.is_scan:
            if action in ('close_minigame', 'close_data'):
                raise SkillCancelled('scan-manual-cleanup-required; automatic close is forbidden')
            if action != 'use_task':
                raise SkillCancelled('SubmitScan permits only one ordinary targeted Use')
            if (not isinstance(command, dict) or type(command.get('taskIndex')) is not int
                    or command['taskIndex'] != self.task_index):
                raise SkillCancelled('SubmitScan requires exact targeted Use')
            if self.use_request_id is not None:
                raise SkillCancelled('scan Use already consumed; never retry')
            scan = self.scan_state()
            if self._panels(scan.get('taskExecution')):
                raise SkillCancelled('scan use refused while any panel is open')
        def checked_reader():
            self.check()
            value = self.reader()
            self.check()
            return value
        current = sweep if self.is_sweep else simon if self.is_simon else shields if self.is_shields else scan if self.is_scan else data if self.is_data and action in ('use_task', 'solve_data') else read_fresh_state(self.initial, checked_reader)
        self.check()
        if not close:
            self._require_living_input(current)
            self._input_assignment(current)
            fool_task_input.require_command(self.initial, current, self.task_index, command)
        require_bridge(current, "guarded_tasks")
        if self._identity(current) != self.context:
            raise SkillCancelled('task context changed')
        if self.is_scan and ((current.get('bridge') or {}).get('intentContextToken') != self._scan_intent
                or self._assignment(current) != self._sample_assignment):
            self._scan_revoked = True
            raise SkillCancelled('scan intent or assignment changed')
        task = self._task(current)
        action = command if isinstance(command, str) else command.get('action')
        if self.task_index is not None:
            if not self.task or not task:
                raise SkillCancelled('task disappeared; completion is unverified')
            if type(task.get("instanceId")) is not int or type(self.task.get("instanceId")) is not int:
                raise SkillCancelled("task identity unavailable")
            if any(task.get(key) != self.task.get(key) for key in ('index','taskType','instanceId')):
                raise SkillCancelled('task identity changed')
            # The final transport refresh may differ from the worker's earlier
            # observation. Never let Python equality/truthiness coerce a newer
            # malformed receipt into permission to dispatch.
            try:
                require_task_receipt(self.task, task)
            except RuntimeError as exc:
                raise SkillCancelled(str(exc)) from None
            sample_action = self.task.get('taskType') == 'InspectSample' and action in ('task_ui_click', 'use_task')
            expected_step = self._sample_step if sample_action else self.task.get('step')
            if sample_action and self._assignment(current) != self._sample_assignment:
                raise SkillCancelled('sample assignment changed')
            if sample_action and self._sample_intent is not None and (current.get('bridge') or {}).get('intentContextToken') != self._sample_intent:
                raise SkillCancelled('sample intent changed')
            if not close and (task.get('step') != expected_step or task.get('complete')):
                raise SkillCancelled('task stage changed')
            if not close:
                self._require_station_stage(current, task, action)
        bridge = current.get('bridge') or {}
        execution = current.get('taskExecution') or {}
        if not isinstance(execution, dict):
            raise SkillCancelled("task execution metadata unavailable")
        token = execution.get('contextToken')
        if (type(bridge.get('taskActionGuardVersion')) is not int or bridge['taskActionGuardVersion'] != 1
                or type(execution.get('version')) is not int or execution['version'] != 1
                or not isinstance(token,str) or not token):
            raise RuntimeError('guarded task execution metadata unavailable; use matching bridge/Python')
        panels = self._panels(execution)
        if close and not panels:
            raise NoTaskPanel()
        if close:
            raise SkillCancelled('normal-task-close-input-unavailable; normal closure or manual cleanup required')
        if action == "use_task":
            self._require_focused_use(current, command)
            if panels:
                raise SkillCancelled("task use refused while a panel is open")
            if self.task and self.task.get('taskType') == 'InspectSample' and self.use_request_id is not None:
                if not self._sample_reopen:
                    raise SkillCancelled('sample reopen requires observed processing receipt')
                self._sample_reopen = False
        else:
            if self.use_request_id is not None:
                opened = execution.get("lastUse")
                if not isinstance(opened, dict) or opened.get("requestId") != self.use_request_id:
                    raise SkillCancelled("task panel ownership is unverified")
                owned = self._panels(opened)
                if not owned:
                    raise SkillCancelled("task open did not establish panel ownership")
                self.owned_panels = owned
            elif token != self.initial_panel_token:
                raise SkillCancelled("initial panel context changed")
            if not panels or panels != self.owned_panels:
                raise SkillCancelled("owned task panel was replaced")
        if self.is_sample and action == 'task_ui_click' and self._sample_contract_seen:
            import sample_handoff
            expected = self._sample_ready
            if (expected is None or not isinstance(command, dict) or set(command) != set(expected)
                    or any(type(command[k]) is not type(v) or command[k] != v for k, v in expected.items())
                    or self._sample_ready_stage in self._sample_sent_stages
                    or not sample_handoff.state_agrees(self._sample_ready_receipt, current,
                        self.task, self.initial, panels=[self._sample_ready_receipt['openedPanelId']])):
                raise SkillCancelled('Sample exact current owned choice is not armed or already consumed')
            # Consume before any socket scheduling, including failed connect/ACK.
            self._sample_sent_stages.add(self._sample_ready_stage)
            self._sample_selection_sent |= self._sample_ready_stage == 'selection'
            self._sample_ready = self._sample_ready_receipt = self._sample_ready_stage = None
        if action == 'sweep_ui_arm':
            if (not self.is_sweep or self._sweep_revoked or self._sweep_tracker is None
                    or self._sweep_tracker.ready is None or self.use_request_id is None):
                raise SkillCancelled('Sweep input was not armed by this worker native observation')
            expected = self._sweep_tracker.ready
            if (not isinstance(command, dict) or set(command) != set(expected)
                    or any(command[k] != v or type(command[k]) is not type(v) for k, v in expected.items())
                    or panels != (self._sweep_tracker.last['panelId'],)
                    or execution.get('contextToken') != self._sweep_panel_context):
                self.revoke_sweep()
                raise SkillCancelled('Sweep exact observed panel, stage, epoch, revision and handle required')
            # Consume before any transport, including failed connect or lost ACK.
            self._sweep_tracker.consume(command)
        if action == 'memory_ui_click':
            if (not self.is_simon or self._simon_revoked or self._simon_tracker is None
                    or self._simon_tracker.ready is None or self.use_request_id is None):
                raise SkillCancelled('Simon input was not armed by this worker native observation')
            expected = self._simon_tracker.ready
            if (not isinstance(command, dict) or set(command) != set(expected)
                    or any(command[k] != v or type(command[k]) is not type(v) for k, v in expected.items())
                    or panels != (self._simon_tracker.last['panelId'],)
                    or execution.get('contextToken') != self._simon_panel_context):
                self.revoke_simon()
                raise SkillCancelled('Simon exact observed panel, stage, epoch, revision and handle required')
            # Consume before any transport, including failed connect or lost ACK.
            self._simon_tracker.consume(command)
        if action == 'shield_ui_click':
            require_bridge(current, 'shields_input')
            if (not self.is_shields or self.use_request_id is None or self._shields_revoked
                    or self._shields_ready is None):
                raise SkillCancelled('Shields choice consumed, revoked, or not armed by native observation')
            expected = self._shields_ready
            if (not isinstance(command, dict)
                    or any(command.get(key) != value or type(command.get(key)) is not type(value)
                           for key, value in expected.items())
                    or panels != (self._shields_panel_id,)
                    or command['choiceHandle'] in self._shields_handles):
                self.revoke_shields()
                raise SkillCancelled('Shields exact task panel, revision, and choice handle required')
            # Consume before scheduling any socket write, including cancellation
            # or lost ACK. Only a fresh native off-to-on receipt arms another tile.
            self._shields_handles.add(command['choiceHandle'])
            self._shields_revision = command['revision']
            self._shields_ready = None
            self._shields_acknowledged = False
        if action == 'solve_data':
            require_bridge(current, 'data_transfer_input')
            if not self.is_data or self.use_request_id is None:
                raise SkillCancelled('Data transfer requires this worker-owned targeted opening')
            if self._data_consumed or self._data_revoked:
                raise SkillCancelled('Data transfer attempt consumed or revoked; never retry')
            if (self._data_ready is None or not isinstance(command, dict)
                    or set(command) != set(self._data_ready)
                    or any(command[k] != v or type(command[k]) is not type(v) for k, v in self._data_ready.items())
                    or panels != (self._data_panel_id,) or token != self._data_panel_context):
                self._data_revoked = True
                raise SkillCancelled('Data exact observed ready choice and panel context required')
            if (not isinstance(command, dict) or command.get('taskIndex') != task['index']
                    or type(command.get('taskIndex')) is not int
                    or command.get('taskInstanceId') != task['instanceId']
                    or type(command.get('taskInstanceId')) is not int
                    or command.get('expectedStep') != task['step']
                    or type(command.get('expectedStep')) is not int
                    or any(not isinstance(command.get(k), str) or not 0 < len(command[k]) <= 256
                           for k in ('panelToken', 'choiceHandle'))):
                raise SkillCancelled('Data exact task panel and choice handle required')
            import native_intent
            intent = native_intent.token(current)
            if intent is None or self._data_intent is not None and intent != self._data_intent:
                self._data_revoked = True
                raise SkillCancelled('Data native intent changed or unavailable')
            self._data_intent = intent
            # Consumed before socket scheduling. An uncertain send/ACK cannot
            # rearm the same worker, even before native consumption is observed.
            self._data_consumed = True
            self._data_ready = None
        payload = {'action':command} if isinstance(command,str) else dict(command)
        payload.update(taskContextToken=token, requestId=uuid.uuid4().hex)
        if action == "shield_ui_click":
            self._shields_last_request_id = payload["requestId"]
        if action in ("task_ui_click", "solve_data", "shield_ui_click", "memory_ui_click", "sweep_ui_arm"):
            if self.task and self.task.get('taskType') == 'InspectSample':
                token = payload.get('panelToken')
                intent = bridge.get('intentContextToken')
                if self._sample_token is not None and token != self._sample_token:
                    raise SkillCancelled('sample attempt identity changed')
                if self._sample_intent is not None and intent != self._sample_intent:
                    raise SkillCancelled('sample intent changed')
                self._sample_token, self._sample_intent = token, intent
                self._sample_selection_sent |= self._sample_stage == 'selection'
            import native_intent
            payload = native_intent.attach(current, payload)
        if action == "use_task":
            if self.is_sample and self._sample_use_state is None:
                self._sample_use_state = copy.deepcopy(current)
            self.use_request_id = payload["requestId"]
        self._prepared_input = (json.dumps(payload, sort_keys=True, separators=(',', ':')),
                                copy.deepcopy(current))
        return payload

    def panel_preflight(self, read_status, *, resume=False):
        """Check the same panel support before routing and before requesting Use.

        Retain only a fixed refusal code for the operator. Existing native
        admission, ownership and dispatch checks still control every input.
        """
        if 'protocol' not in self.initial['bridge']:
            return read_status()
        try:
            status = read_status()
        except (OSError, RuntimeError, ValueError, TypeError, KeyError, AttributeError):
            self.panel_issue = 'unverified'
            raise
        if status.get('supported') is not True:
            self.panel_issue = 'unavailable' if status.get('supported') is False else 'unverified'
            raise RuntimeError('Task panel support unavailable.')
        if not resume and (any(status.get(k) is not False for k in ('active', 'pending', 'consumed'))
                or status.get('panelToken') is not None or status.get('panelId') is not None
                or status.get('armed', False) is not False or status.get('choices') != []
                or self.is_shields and status.get('phase') != 'unavailable'):
            self.panel_issue = 'unverified'
            raise RuntimeError('Task panel is not idle before Use.')
        if self.is_simon or self.is_sweep:
            # The protocol-4 validators have already checked the digest shape.
            digest = status['configDigest']
            if self._panel_profile is not None and self._panel_profile != digest:
                self.panel_issue = 'changed'
                raise RuntimeError('Task profile changed during approach.')
            self._panel_profile = digest
        return status

    def _require_station_stage(self, current, task, action):
        if (task.get('taskType') == 'FixWiring' or action == 'solve_wiring') and any(
                'protocol' in s['bridge'] for s in (self.initial, current)):
            raise SkillCancelled('Wiring requires manual input')
        if self.is_data and action == 'solve_data' and any('protocol' in s['bridge'] for s in (self.initial, current)):
            from data_task_stage import focused_binding
            station = focused_binding(current, task)
            if ('protocol' not in current['bridge'] or station is None
                    or station != focused_binding(self.initial, self.task)):
                self._data_revoked = True
                raise SkillCancelled('Data station changed before transfer')
        if (task.get('taskType') != 'DivertPower'
                or not any('protocol' in s['bridge'] for s in (self.initial, current))):
            return
        from focused_task_support import accept_stage
        if ('protocol' not in current['bridge'] or not accept_stage(self.task)
                or not accept_stage(task) or self.task['room'] != task['room']):
            raise SkillCancelled('Divert Power requires the original Accept stage and room')

    def _require_focused_use(self, current, command, *, prepared=None):
        # Selection can precede navigation. Only the two fresh Use snapshots
        # must be stationary. A focused request cannot drop into legacy mode.
        snapshots = (self.initial, current) if prepared is None else (self.initial, prepared, current)
        if not any('protocol' in (state.get('bridge') or {}) for state in snapshots):
            return
        bridge = current.get('bridge') or {}
        if ('protocol' not in bridge or type(bridge.get('movementLeaseVersion')) is not int
                or bridge['movementLeaseVersion'] != 1 or bridge.get('movementActive') is not False):
            raise SkillCancelled('task use requires confirmed movement release')
        if self.is_scan:
            if not self.scan_admitted or self._scan_revoked:
                raise SkillCancelled('Scan observation has not been admitted.')
            self.require_scan_context(current)
        # Approach readiness can disappear while stopping or opening the
        # endpoint. Recheck the normal HUD on each fresh snapshot, without
        # substituting console catalog matches or a nearby task of that type.
        from task_console_creep import matches_native_task_use
        if (not isinstance(command, dict) or type(command.get('taskIndex')) is not int
                or command['taskIndex'] != self.task_index or self.task is None):
            raise SkillCancelled('focused Use requires the selected task index')
        from focused_task_support import FIXED_STATIONS
        if self.task.get('taskType') in FIXED_STATIONS:
            from focused_task_support import fixed_binding
            selected = fixed_binding(self.initial, self.task)
            if (selected is None or (command.get('x'), command.get('y')) != selected[-2:]
                    or any(fixed_binding(s, self._task(s)) != selected for s in snapshots[1:])):
                raise TaskConsoleUnavailable('focused task console changed before Use')
        elif self.is_data or self.task.get('taskType') == 'DivertPower':
            if self.is_data:
                from data_task_stage import focused_binding as binding
            else:
                from focused_task_support import power_binding as binding
            destination = binding(current, self._task(current))
            if (destination is None or destination != binding(self.initial, self.task)
                    or (command.get('x'), command.get('y')) != destination[-2:]):
                raise TaskConsoleUnavailable('task console no longer matches the destination')
        if not matches_native_task_use(current.get('interaction'), command,
                                       self.task_index, self.task.get('instanceId')):
            raise TaskConsoleUnavailable('focused Use requires the current matching HUD console')

    @staticmethod
    def _require_living_input(state):
        player = state.get('self') if isinstance(state, dict) else None
        if not isinstance(player, dict) or player.get('alive') is not True:
            raise SkillCancelled('normal task input requires positive living self evidence')

    @staticmethod
    def _input_assignment(state):
        try:
            return normal_task_assignment(state)
        except RuntimeError as exc:
            raise SkillCancelled(str(exc)) from None

    def validate_dispatch(self, payload, *, check_budget=lambda: None):
        """Revalidate a prepared input inside the final send fence, without rearming it."""
        prepared, self._prepared_input = self._prepared_input, None
        self.check_current()
        if (prepared is None or not isinstance(payload, dict)
                or json.dumps(payload, sort_keys=True, separators=(',', ':')) != prepared[0]):
            raise SkillCancelled('task input is not this runtime\'s unconsumed prepared request')
        self._require_living_input(self.initial)
        before = prepared[1]
        def checked_reader():
            check_budget()
            self.check_current()
            value = self.reader()
            self.check_current()
            check_budget()
            return value
        current = read_fresh_state(before, checked_reader)
        self.check_current()
        self._require_living_input(current)
        if payload.get('action') not in ('close_minigame', 'close_data'):
            fool_task_input.require_command(self.initial, current, self.task_index, payload, prepared=before)
        require_bridge(current, 'guarded_tasks')
        if (self._identity(current) != self.context
                or self._input_assignment(current) != self._input_assignment(before)):
            raise SkillCancelled('prepared task lifecycle or assignment changed before dispatch')
        if self.task_index is not None:
            prior, task = self._task(before), self._task(current)
            try:
                require_task_receipt(prior, task)
            except RuntimeError as exc:
                raise SkillCancelled(str(exc)) from None
            if any(task.get(key) != prior.get(key) for key in ('step', 'complete')):
                raise SkillCancelled('prepared task progress changed before dispatch')
            self._require_station_stage(current, task, payload.get('action'))
        execution, previous = current.get('taskExecution'), before.get('taskExecution')
        bridge, old_bridge = current.get('bridge') or {}, before.get('bridge') or {}
        if (type(bridge.get('taskActionGuardVersion')) is not int or bridge['taskActionGuardVersion'] != 1
                or not isinstance(execution, dict) or type(execution.get('version')) is not int
                or execution['version'] != 1 or execution.get('contextToken') != payload.get('taskContextToken')
                or self._panels(execution) != self._panels(previous)
                or execution.get('lastUse') != previous.get('lastUse')
                or bridge.get('intentContextToken') != old_bridge.get('intentContextToken')):
            raise SkillCancelled('prepared task panel, lease or intent changed before dispatch')
        if payload.get('action') == 'use_task':
            self._require_focused_use(current, payload, prepared=before)
            if self.is_data:
                self._data_use_before = copy.deepcopy(execution)
                self._data_last = copy.deepcopy(current)
        self.check_current()


@contextmanager
def bind_runtime(runtime):
    token=_ACTIVE.set(runtime)
    try:
        yield runtime
    finally:
        _ACTIVE.reset(token)


def check_cancelled():
    runtime=_ACTIVE.get()
    if runtime is not None:
        runtime.check_current()


def require_render_catalog(status):
    """NativeTaskSolver.Refresh advertises only these normal panel families in v4."""
    names = status.get('supportedTypes') if isinstance(status, dict) else None
    allowed = ('UnlockManifolds', 'DivertPower', 'InspectSample', 'StartReactor', 'CalibrateDistributor')
    if (type(names) is not list or len(names) > len(allowed)
            or any(type(name) is not str or name not in allowed for name in names)
            or len(set(names)) != len(names) or type(status.get('version')) is not int
            or status['version'] != 4 or status.get('statusError')):
        raise RuntimeError('Reviewed native task protocol 4 support list unavailable.')


def record_click_result(state, task, current, panel, count):
    """Record a terminal observation only after all normal choices were acknowledged."""
    runtime = _ACTIVE.get()
    if ('protocol' not in (state.get('bridge') or {})
            and (runtime is None or 'protocol' not in runtime.initial['bridge'])):
        return
    from focused_task_support import click_result
    receipt = click_result(state, task, current)
    if (runtime is None or runtime.focused_click_result is not None
            or runtime.task != task or not runtime.use_request_id or not panel
            or receipt is None or count != (10 if task['taskType'] == 'UnlockManifolds' else 1)):
        raise RuntimeError('Focused task completion lacks the full acknowledged panel sequence.')
    runtime.focused_click_result = receipt


def active_runtime():
    """Return the worker-local runtime; never invent an unbound scan owner."""
    runtime = _ACTIVE.get()
    if runtime is None:
        raise RuntimeError('scan observation needs an injected task runtime')
    return runtime


def adopt_sample_processing(task, click):
    runtime = _ACTIVE.get()
    return True if runtime is None else runtime.adopt_sample_processing(task, click)


def observe_sample_handoff(click):
    runtime = _ACTIVE.get()
    return None if runtime is None else runtime.observe_sample_handoff(click)


def sample_handoff_waits_ready():
    runtime = _ACTIVE.get()
    return bool(runtime is not None and runtime.sample_handoff_enabled
        and runtime._sample_contract_seen and not runtime._sample_handoff_ready)


def sample_completion():
    runtime = _ACTIVE.get()
    if runtime is not None:
        runtime.sample_completion()


def sample_handoff_waits_closed():
    runtime = _ACTIVE.get()
    return bool(runtime is not None and runtime.sample_handoff_enabled and runtime._sample_contract_seen)


def guarded_payload(command, *, reader=None, task_index=None):
    runtime=_ACTIVE.get()
    if runtime is None:
        if reader is None:
            raise RuntimeError('task action needs an injected state reader')
        runtime=TaskRuntime(reader,task_index=task_index)
    return runtime.payload(command)


def endpoint_command(host, port, command, *, reader=None, task_index=None, timeout=2.0):
    check_cancelled()
    if host not in ('127.0.0.1','localhost','::1'):
        raise ValueError('task endpoint must remain local')
    status = command == 'status'
    runtime = _ACTIVE.get()
    try:
        if not status and runtime is None:
            if reader is None:
                raise RuntimeError('task action needs an injected state reader')
            runtime = TaskRuntime(reader, task_index=task_index)
        prepared = None if status else runtime.payload(command)
        payload = 'status' if status else json.dumps(prepared,separators=(',',':'))
    except NoTaskPanel:
        return {"ok": True, "noop": "no-active-panel"}
    deadline=time.monotonic()+timeout
    def remaining():
        value=deadline-time.monotonic()
        if value<=0:raise TimeoutError('task endpoint deadline')
        return value
    observer = observer_from(runtime.observer_factory) if runtime is not None and not status else None
    attempted=False; sent=False; acknowledged=False
    try:
        with socket.create_connection((host,port),timeout=remaining()) as sock:
            check_cancelled()
            sock.settimeout(remaining())
            def send():
                nonlocal sent
                if runtime is not None: runtime.check_current()
                if not status: runtime.validate_dispatch(prepared, check_budget=remaining)
                sock.settimeout(remaining())
                if runtime is not None: runtime.check_current()
                sent=True
                if (runtime is not None and runtime.is_shields and isinstance(command, dict)
                        and command.get('action') == 'use_task'):
                    runtime._shields_use_dispatched = True
                sock.sendall(payload.encode()+b'\n')
            # A recorder may wait on its lock. Keep that wait outside the
            # generation fence, then revalidate before any gameplay send.
            attempted = not status
            emit(observer, 'dispatch')
            runtime.dispatch(send) if runtime is not None else send()
            data=b''
            while b'\n' not in data:
                check_cancelled()
                if len(data)>=1024*1024:raise ValueError('task endpoint response limit')
                sock.settimeout(remaining());chunk=sock.recv(min(65536,1024*1024+1-len(data)))
                if not chunk:raise ConnectionError('task endpoint disconnected')
                data+=chunk
            result=json.loads(data.split(b'\n',1)[0].decode('utf-8'))
            if not isinstance(result,dict):raise ValueError('task endpoint response shape')
            check_cancelled()
            # TargetedTaskActionServer echoes exactly the queued index and
            # coordinates. An uncertain opening must not permit puzzle input.
            if (not status and prepared.get('action') == 'use_task'
                    and 'protocol' in runtime.initial['bridge'] and result.get('ok') is not False
                    and (result.get('ok') is not True or result.get('queued') != 'use_task'
                         or type(result.get('taskIndex')) is not int
                         or result['taskIndex'] != prepared['taskIndex']
                         or any(type(result.get(k)) not in (int, float) or result[k] != prepared[k]
                                for k in ('x', 'y')))):
                raise RuntimeError('targeted Use acknowledgement is unverified')
            ack = 'rejected' if result.get('ok') is False else ('queued' if result.get('ok') is True and (result.get('queued') is True or isinstance(result.get('queued'), str) and bool(result['queued'])) else 'unknown')
            emit(observer, 'ack', ack);acknowledged=True
            if result.get('ok') is False:raise RuntimeError('task action rejected')
            return result
    except (OSError,ValueError,UnicodeError,RecursionError):
        if runtime is not None and runtime.is_sweep:
            if not status: runtime._sweep_transport_uncertain = True
            runtime.revoke_sweep()
        if runtime is not None and runtime.is_simon:
            if not status: runtime._simon_transport_uncertain = True
            runtime.revoke_simon()
        raise RuntimeError('task endpoint failed; dispatched action outcome may be unknown') from None
    except Exception:
        if runtime is not None and runtime.is_sweep:
            if not status: runtime._sweep_transport_uncertain = True
            runtime.revoke_sweep()
        if runtime is not None and runtime.is_simon:
            if not status: runtime._simon_transport_uncertain = True
            runtime.revoke_simon()
        raise
    finally:
        if runtime is not None and not status:
            runtime._prepared_input = None
        if attempted and not acknowledged:
            emit(observer, 'ack', 'unknown' if sent else 'not_sent')
