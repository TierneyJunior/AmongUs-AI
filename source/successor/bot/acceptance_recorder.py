"""Allowlisted acceptance evidence recorder; no controller or game imports.

All recorded strings are fixed tokens, except the candidate manifest SHA-256.
This records evidence declarations, not proof of truth or a game-control API.
"""
from __future__ import annotations

import json
import math
import os
from pathlib import Path
import re
import threading
import time
from dataclasses import dataclass
from typing import Callable

RECORDING_SCHEMA = 2

# Case requirements are deliberately explicit. No wildcard evidence or free text.
CASE_PROOFS = {
    "SETUP": {"stack_verified", "local_join_verified"},
    "STOP": {"motion_released", "panel_release_verified"},
    "FM-1": {"whole_match_observed", "useful_play_observed", "single_controller_verified"},
    "FM-2": {"next_match_observed", "transients_reset", "no_stale_replay", "single_controller_verified"},
    "ST-1": {"priority_changed", "priority_effect_observed"},
    "ST-2": {"role_appropriate_effect"},
    "ST-3": {"post_task_useful_effect", "session_continued"},
    "TR-1": {"task_interrupted", "meeting_handled", "gameplay_resumed", "no_stale_actions"},
    "TR-2": {"late_proposal_discarded", "new_valid_action", "no_stale_actions"},
    "TR-3": {"death_guard_observed", "reconnect_observed", "no_stale_replay"},
    "TASK-WIRING": {"task_progress_observed"},
    "TASK-DATA": {"download_progress_observed", "upload_progress_observed"},
    "TASK-SAMPLE": {"sample_started", "pending_yielded", "sample_completed"},
    "TASK-NATIVE": {"task_progress_observed"},
    "TASK-CAFETERIA": {"cafeteria_download_observed"},
    "NAV": {"route_progress_observed", "bounded_recovery_observed"},
    "PERCEPTION": {"rendered_visibility_matched", "occlusion_loss_revoked", "disguise_identity_safe"},
    "FOLLOW": {"visible_follow_observed", "lost_view_follow_stopped"},
    "REPORT": {"report_meeting_observed"},
    "CHAT-VOTE": {"chat_effect_observed", "vote_effect_observed", "vote_privacy_preserved", "no_duplicate_chat"},
    "ROLE-UTILITY": {"role_effect_observed", "invalid_context_rejected"},
    "ROLE-TARGETED": {"role_effect_observed", "invalid_target_rejected"},
    "SABOTAGE-LIGHTS": {"lights_initiation_observed", "owned_map_released", "no_stale_replay"},
    "VENT-ROOT": {"vent_entry_observed", "vent_exit_observed", "no_stale_replay", "session_continued"},
    "KILL": {"kill_effect_observed", "ineligible_kill_rejected"},
    "REPAIR-LIGHTS": {"lights_cleared"},
    "REPAIR-REACTOR": {"reactor_hold_observed", "reactor_released", "reactor_globally_cleared"},
    "REPAIR-OXYGEN": {"oxygen_panel_accepted", "oxygen_globally_cleared"},
    "REPAIR-COMMS": {"comms_cleared"},
    "MP-1": {"synthetic_profile_passed", "unknown_map_rejected"},
    "LATENCY": {"budgets_agreed", "required_deadlines_met", "usable_gameplay_confirmed"},
    "ROLLBACK": {"original_stack_restored", "preserved_stack_launch_verified"},
    "FINAL-SMOKE": {"final_candidate_load_verified", "final_stop_verified"},
    # Optional lifecycle diagnostic, never a substitute for PERCEPTION.
    "VIEW-DIAGNOSTIC": {"metadata_release_observed"},
}
PHASES = {"unavailable", "lobby", "gameplay", "meeting", "results"}
CONDITIONS = {"no_controller", "deterministic", "model_cold", "model_warm", "model_unknown", "offline"}
# Evidence categories are explicit and independent of gameplay permission.
# In particular, an offered chooser intention is not automatically a worker or
# attempted input. Preserve semantic role intent even when its wire action is
# ordinary Kill/Report/Pet; none of these tokens asserts a native effect.
SELECTED_GOALS = frozenset({
    "observe", "task", "patrol", "follow_visible_player", "report", "kill",
    "repair", "sabotage_lights", "vent_enter", "vent_exit", "role_ability",
    "chat", "vote", "wait", "pet", "phantom_start", "phantom_reveal",
    "shapeshift", "engineer_ability", "ghost_protect", "investigate_last_seen",
    "vulture_report", "amnesiac_report", "altruist_report",
    "plaguebearer_infect", "pestilence_kill", "pursuer_trick", "arsonist_douse", "werewolf_kill",
    "maverick_kill", "pelican_devour", "altruist_prepare_report",
    "altruist_prepare_revive", "arsonist_ignite", "sentry_operate", "sentry_request_info", "grenadier_flash", "timemaster_rewind", "medic_shield_attempt", "veteran_alert", "lighter_vision", "pacifist_disrupt", "securityguard_prevent", "convener_gather", "mechanic_remote_repair",
})
# Session policy resolves select_task to task before recording the selection.
OFFERED_GOALS = SELECTED_GOALS | frozenset({"select_task"})
GOALS = SELECTED_GOALS  # Existing callers use GOALS for selected-goal validation.
REASONS = {"task_progress", "urgent_public_alert", "visible_event", "public_meeting", "local_role_goal", "cooldown_wait", "pending_task", "capability_gap", "context_changed", "recovery", "none"}
# Retain the schema-v1 fixed worker vocabulary, including legacy transport
# labels. Acceptance of a token is not proof that a producer emits it. New
# intention-only labels must not inherit worker/input acceptance from GOALS.
WORKER_SKILLS = frozenset({
    "task", "patrol", "follow_visible_player", "report", "kill", "repair",
    "sabotage_lights", "vent_enter", "vent_exit", "role_ability", "chat", "vote",
    "pet", "phantom_start", "phantom_reveal", "shapeshift", "engineer_ability",
    "ghost_protect", "stop", "cleanup", "open_sabotage_map", "hold_sabotage_map",
    "close_sabotage_map", "shapeshift_open", "shapeshift_hold",
    "shapeshift_select", "shapeshift_cancel",
    "vulture_report", "amnesiac_report", "altruist_report",
    "plaguebearer_infect", "pestilence_kill", "pursuer_trick", "arsonist_douse", "werewolf_kill",
    "maverick_kill", "pelican_devour", "altruist_prepare_report",
    "altruist_prepare_revive", "arsonist_ignite", "sentry_operate", "sentry_request_info", "grenadier_flash", "timemaster_rewind", "medic_shield_attempt", "veteran_alert", "lighter_vision", "pacifist_disrupt", "securityguard_prevent", "convener_gather", "mechanic_remote_repair", "nice_guesser_cleanup", "evil_guesser_cleanup",
    "changeling_cleanup",
})
ACTIONS = frozenset({
    "terrorist_self_vote_select", "terrorist_self_vote_confirm",
    "task", "patrol", "follow_visible_player", "report", "kill", "repair",
    "sabotage_lights", "vent_enter", "vent_exit", "role_ability", "chat", "vote",
    "pet", "phantom_start", "phantom_reveal", "shapeshift", "engineer_ability",
    "ghost_protect", "stop", "cleanup", "open_sabotage_map", "hold_sabotage_map",
    "close_sabotage_map", "shapeshift_open", "shapeshift_hold",
    "shapeshift_select", "shapeshift_cancel",
    "vulture_report", "amnesiac_report", "altruist_report",
    "plaguebearer_infect", "pestilence_kill", "pursuer_trick", "arsonist_douse", "werewolf_kill",
    "maverick_kill", "pelican_devour", "altruist_prepare_report",
    "altruist_prepare_revive", "arsonist_ignite", "sentry_operate", "sentry_request_info", "grenadier_flash", "timemaster_rewind", "medic_shield_attempt", "veteran_alert", "lighter_vision", "pacifist_disrupt", "securityguard_prevent", "convener_gather", "mechanic_remote_repair", "nice_guesser_cleanup", "evil_guesser_cleanup",
    "changeling_cleanup",
})
ACKS = {"queued", "click_dispatched", "rejected", "not_sent", "unknown"}
SOURCES = {"fresh_local_observation", "human_view", "offline_fixture"}
OUTCOMES = {"PASS", "FAIL", "BLOCKED", "NOT-RUN"}
RESULT_REASONS = {"criteria_met", "unexpected_effect", "missing_capability", "missing_peer", "wrong_stack", "no_evidence", "not_scheduled", "window_ended", "budget_exceeded", "safety_stop", "candidate_changed", "recorder_incomplete", "inconclusive", "fixture_failed"}
METRICS = {"observation_age_ms", "event_to_replan_ms", "event_to_effect_ms", "inference_ms", "dispatch_to_ack_ms", "dispatch_to_effect_ms", "cancel_to_release_ms", "cancel_to_generation_ms", "cancel_to_motion_release_ms", "cancel_to_panel_release_ms", "first_useful_action_ms", "next_match_action_ms", "frame_time_ms", "fps", "vote_deadline_margin_ms", "cpu_percent", "gpu_percent", "ram_mib"}
COUNTERS = {"manual_controller_restarts", "manual_cli_handoffs", "duplicate_actions", "duplicate_chat", "stale_actions", "missed_vote_windows", "orphan_workers"}
PANEL_METRICS = frozenset({'controller_cpu_percent', 'controller_working_set_mib', 'controller_max_tick_ms'})
MAX_EVENTS = 20000
MAX_DURATION_MS = 86_400_000


class RecorderError(ValueError):
    """Fixed error codes only. Never interpolate a rejected input or exception."""


def _token(value, allowed):
    if type(value) is not str or value not in allowed:
        raise RecorderError("invalid-token")
    return value


def _integer(value, maximum=MAX_DURATION_MS):
    if type(value) is not int or not 0 <= value <= maximum:
        raise RecorderError("invalid-integer")
    return value


def _boolean(value):
    if type(value) is not bool:
        raise RecorderError("invalid-boolean")
    return value


@dataclass
class _Action:
    case: str
    kind: str
    round_index: int
    dispatched_ms: int
    cancelled: bool = False
    ack: str | None = None
    effect: bool = False


class Recorder:
    """Bounded, thread-safe, memory-only hot path; explicit local export.

    Round indices and action numbers are recorder-local ordinals, never game IDs.
    Every candidate receives a NEW recorder; this class cannot import old passes.
    One terminal result per case; a rerun uses a new recorder/attempt artifact.
    """

    def __init__(self, manifest_sha256: str, *, clock: Callable[[], float] = time.monotonic):
        if type(manifest_sha256) is not str or not re.fullmatch(r"[0-9a-f]{64}", manifest_sha256):
            raise RecorderError("invalid-manifest-digest")
        self._clock = clock
        self._start = clock()
        if type(self._start) not in (int, float) or not math.isfinite(self._start):
            raise RecorderError("invalid-clock")
        self._last_clock = self._start
        self._last_ms = 0
        self._events = []
        self._actions = {}
        self._evidence = {case: set() for case in CASE_PROOFS}
        self._results = {}
        self._counts = {key: 0 for key in COUNTERS}
        self._incomplete = False
        self._sealed = False
        self._lock = threading.RLock()
        self._manifest_sha256 = manifest_sha256
        self._emit("session", manifest_sha256=manifest_sha256, schema_version=RECORDING_SCHEMA)

    def invalidate(self):
        """Evidence failure never becomes a gameplay stop/cancel failure."""
        with self._lock:
            self._incomplete = True

    def _time(self):
        now = self._clock()
        if type(now) not in (int, float) or not math.isfinite(now):
            self._incomplete = True
            raise RecorderError("invalid-clock")
        elapsed = int((now - self._start) * 1000)
        if now < self._last_clock or elapsed < self._last_ms or elapsed > MAX_DURATION_MS:
            self._incomplete = True
            raise RecorderError("invalid-clock")
        self._last_clock = now
        return elapsed

    def _emit(self, kind, **fields):
        if self._sealed:
            raise RecorderError("sealed")
        if "elapsed_ms" in fields or "seq" in fields:
            self._incomplete = True
            raise RecorderError("reserved-event-field")
        if len(self._events) >= MAX_EVENTS:
            self._incomplete = True
            raise RecorderError("event-limit")
        elapsed = self._time()
        event = {"seq": len(self._events) + 1, "elapsed_ms": elapsed, "kind": kind, **fields}
        self._events.append(event)
        self._last_ms = elapsed
        return elapsed

    def _case(self, case):
        _token(case, CASE_PROOFS)
        if case in self._results:
            raise RecorderError("case-already-finished")
        return case

    def observation(self, case, *, phase, round_index, condition, perception, observation_age_ms):
        with self._lock:
            self._case(case)
            fields = {"phase": _token(phase, PHASES), "round_index": _integer(round_index, 100),
                      "condition": _token(condition, CONDITIONS),
                      "perception": _token(perception, {"available", "unknown"}),
                      "observation_age_ms": None if observation_age_ms is None else _integer(observation_age_ms)}
            self._emit("observation", case=case, **fields)

    def selection(self, case, *, goal, available, reason):
        with self._lock:
            self._case(case)
            goal = _token(goal, SELECTED_GOALS)
            reason = _token(reason, REASONS)
            if type(available) not in (list, tuple) or not 1 <= len(available) <= len(OFFERED_GOALS):
                raise RecorderError("invalid-goals")
            choices = sorted({_token(item, OFFERED_GOALS) for item in available})
            if goal not in choices:
                raise RecorderError("unavailable-goal")
            self._emit("selection", case=case, goal=goal, available=choices, reason=reason)

    def dispatch(self, case, *, action, round_index):
        with self._lock:
            self._case(case)
            action = _token(action, ACTIONS)
            round_index = _integer(round_index, 100)
            number = len(self._actions) + 1
            at = self._emit("dispatch", case=case, action_number=number, action=action, round_index=round_index)
            self._actions[number] = _Action(case, action, round_index, at)
            return number

    def _action(self, number):
        _integer(number, MAX_EVENTS)
        if number not in self._actions:
            raise RecorderError("unknown-action")
        action = self._actions[number]
        self._case(action.case)
        return action

    def acknowledgement(self, action_number, *, status):
        with self._lock:
            action = self._action(action_number)
            status = _token(status, ACKS)
            if action.ack is not None:
                raise RecorderError("ack-already-recorded")
            at = self._emit("ack", case=action.case, action_number=action_number, status=status)
            action.ack = status
            return at - action.dispatched_ms

    def cancel(self, action_number):
        with self._lock:
            action = self._action(action_number)
            if action.cancelled:
                raise RecorderError("already-cancelled")
            self._emit("cancel", case=action.case, action_number=action_number)
            action.cancelled = True

    def evidence(self, case, *, proof, source, expected, round_index, action_number=None):
        """Record a deliberately verified observation, never an ACK conversion.

        With action_number, round mismatch/cancelled actions cannot establish a pass.
        Whole-match/lifecycle/human observations need no individual action number.
        """
        with self._lock:
            self._case(case)
            proof = _token(proof, CASE_PROOFS[case])
            source = _token(source, SOURCES)
            expected = _boolean(expected)
            round_index = _integer(round_index, 100)
            if (case == "MP-1") != (source == "offline_fixture"):
                raise RecorderError("wrong-evidence-source")
            action = None
            if action_number is not None:
                action = self._action(action_number)
                if action.case != case or action.round_index != round_index or action.cancelled:
                    raise RecorderError("stale-or-mismatched-action")
                if expected and action.ack in {"rejected", "not_sent"}:
                    raise RecorderError("effect-contradicts-ack")
            self._emit("effect", case=case, proof=proof, source=source, expected=expected,
                       round_index=round_index, action_number=action_number)
            if expected:
                self._evidence[case].add(proof)
                if action is not None:
                    action.effect = True
            else:
                # A failed observation is sticky for this attempt, even after a later success.
                self._evidence[case].add("unexpected_effect")

    def worker(self, case, *, skill, stage, outcome="none", elapsed_ms=0):
        """Classification only. A returned worker never implies a native effect."""
        with self._lock:
            self._case(case)
            skill = _token(skill, WORKER_SKILLS)
            stage = _token(stage, {"start", "cancel", "completion"})
            outcome = _token(outcome, {"none", "returned", "cancelled", "pending", "failed", "uncertain", "not-sent"})
            elapsed_ms = _integer(elapsed_ms)
            if (stage == "completion") == (outcome == "none"):
                raise RecorderError("invalid-worker-classification")
            self._emit("worker", case=case, skill=skill, stage=stage, outcome=outcome, duration_ms=elapsed_ms)

    def proposal(self, case, *, purpose, status, elapsed_ms):
        with self._lock:
            self._case(case)
            purpose = _token(purpose, {"goal", "chat", "vote", "role", "meeting_role"})
            status = _token(status, {"returned", "invalid", "error", "timeout", "obsolete", "cancelled"})
            elapsed_ms = _integer(elapsed_ms)
            self._emit("proposal", case=case, purpose=purpose, status=status, duration_ms=elapsed_ms)

    def metric(self, case, *, name, condition, value, source="human_view"):
        with self._lock:
            self._case(case)
            name = _token(name, METRICS | PANEL_METRICS)
            if name in PANEL_METRICS and source != 'fresh_local_observation':
                raise RecorderError("invalid-panel-metric-source")
            condition = _token(condition, CONDITIONS)
            if name == "vote_deadline_margin_ms":
                if type(value) is not int or not -MAX_DURATION_MS <= value <= MAX_DURATION_MS:
                    raise RecorderError("invalid-integer")
            else:
                _integer(value, MAX_DURATION_MS)
            if name in {"cpu_percent", "gpu_percent", "controller_cpu_percent"} and value > 100:
                raise RecorderError("invalid-percentage")
            self._emit("metric", case=case, name=name, condition=condition, value=value, source=_token(source,SOURCES))

    def counter(self, *, name, value):
        with self._lock:
            name = _token(name, COUNTERS)
            value = _integer(value, MAX_EVENTS)
            if value < self._counts[name]:
                raise RecorderError("counter-rewound")
            self._emit("counter", name=name, value=value)
            self._counts[name] = value

    def finish(self, case, *, outcome, reason, human_confirmed=False):
        with self._lock:
            self._case(case)
            outcome = _token(outcome, OUTCOMES)
            reason = _token(reason, RESULT_REASONS)
            human_confirmed = _boolean(human_confirmed)
            if outcome == "PASS":
                if not human_confirmed or reason != "criteria_met":
                    raise RecorderError("human-confirmation-required")
                if self._incomplete or not CASE_PROOFS[case] <= self._evidence[case]:
                    raise RecorderError("evidence-incomplete")
                if "unexpected_effect" in self._evidence[case]:
                    raise RecorderError("unexpected-effect-present")
            elif reason == "criteria_met":
                raise RecorderError("invalid-result-reason")
            self._emit("result", case=case, outcome=outcome, reason=reason, human_confirmed=human_confirmed)
            self._results[case] = outcome

    def summary(self, *, required_cases):
        with self._lock:
            if type(required_cases) not in (list, tuple) or not required_cases:
                raise RecorderError("invalid-required-cases")
            required = sorted({_token(case, CASE_PROOFS) for case in required_cases})
            matrix = {case: self._results.get(case, "NOT-RUN") for case in CASE_PROOFS}
            # Incomplete recorder evidence cannot leave any earlier PASS effective.
            if self._incomplete:
                matrix = {case: "BLOCKED" if value == "PASS" else value for case, value in matrix.items()}
            statuses = [matrix[case] for case in required]
            if any(self._counts.values()) or any(value == "FAIL" for value in statuses):
                overall = "FAIL"
            elif self._incomplete or any(value in {"BLOCKED", "NOT-RUN"} for value in statuses):
                overall = "BLOCKED"
            else:
                overall = "PASS"
            return {"schema_version": RECORDING_SCHEMA, "scope": "declared_required_cases_only", "manifest_sha256": self._manifest_sha256,
                    "complete": not self._incomplete, "overall": overall,
                    "required_cases": required, "cases": matrix,
                    "counters": dict(self._counts), "event_count": len(self._events)}

    def export(self, path, *, required_cases):
        """Seal and exclusively write a new local JSON file. No overwrite.

        Use a private destination directory. POSIX mode is 0600; this does not
        establish a restrictive Windows DACL. Destination permissions apply.

        Call outside timing-critical loops. A crash before export leaves no accepted
        evidence; the recorder deliberately has no background persistence thread.
        """
        with self._lock:
            if self._sealed:
                raise RecorderError("sealed")
            summary = self.summary(required_cases=required_cases)
            payload = json.dumps({"summary": summary, "events": self._events},
                                 allow_nan=False, sort_keys=True, separators=(",", ":"))
            flags = os.O_WRONLY | os.O_CREAT | os.O_EXCL
            if hasattr(os, "O_NOFOLLOW"):
                flags |= os.O_NOFOLLOW
            try:
                fd = os.open(Path(path), flags, 0o600)
                with os.fdopen(fd, "w", encoding="utf-8") as handle:
                    handle.write(payload + "\n")
                    handle.flush()
                    os.fsync(handle.fileno())
            except OSError:
                self._incomplete = True
                raise RecorderError("export-failed") from None
            self._sealed = True
            return summary
