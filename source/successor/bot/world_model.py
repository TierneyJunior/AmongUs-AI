from __future__ import annotations

import argparse
import json
import math
import os
import socket
import stat
import sys
import tempfile
import time
from pathlib import Path
from typing import Any

import crew_ai
import sabotage_awareness
import scene_observation
import memory_provenance
import fair_view
from local_model_setup import strict_json
from map_profiles import MapProfile, SKELD, profile_for_state

HOST = "127.0.0.1"
BRIDGE_PORT = 47777
DEFAULT_PATH = Path(__file__).resolve().parent / "runtime" / "world_model.json"
MAX_SNAPSHOT_BYTES = 1024 * 1024
MAX_OBSERVATIONS = 80
MAX_TASK_EVENTS = 120
MAX_PLAYER_EVENTS = 40


def now_seconds() -> float:
    return time.time()


def normalize_task_type(task: dict[str, Any]) -> str:
    return str(task.get("taskType") or task.get("runtimeType") or "unknown")


def rounded(value: object, digits: int = 3) -> float | None:
    if type(value) not in (int, float):
        return None
    try:
        number = float(value)
        return round(number, digits) if math.isfinite(number) else None
    except (OverflowError, TypeError, ValueError):
        return None


def nearest_room(x: float, y: float, *, profile: MapProfile = SKELD) -> tuple[str | None, float | None]:
    return profile.nearest_room(x, y)


def _snapshot_size(path: Path) -> int | None:
    try:
        info = path.lstat()
    except FileNotFoundError:
        return None
    if (not stat.S_ISREG(info.st_mode) or info.st_nlink != 1
            or getattr(info, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT):
        raise OSError("Expected a regular diagnostic file without links")
    return info.st_size


class WorldModel:
    """Session memory stays local to this instance unless given a diagnostic path."""
    def __init__(self, path: Path | None = None, *, profile: MapProfile | None = None):
        self.journal = memory_provenance.Journal()
        self._journal_state = None
        self.scene = scene_observation.SceneConsumer()
        self.profile = profile
        self._map_context = None
        self._pending_history = None
        self._history_identity = None
        self._history_sequence = None
        self.path = path
        self._sabotage_session: str | None = None
        self._sabotage_sequence: int | None = None
        self.data = self._fresh()
        if path is not None:
            self.load()

    def _fresh(self) -> dict[str, Any]:
        return {
            "version": 1,
            "updatedAt": None,
            "self": {},
            "game": {},
            "players": {},
            "tasks": {},
            "currentObjective": None,
            "observations": [],
            "taskEvents": [],
            "journal": {"version": 1, "status": "unverified-or-missing", "records": []},
            "historyQuarantine": {"status": "none", "records": 0},
            "sabotage": sabotage_awareness.unknown(),
        }

    def load(self) -> None:
        if self.path is None:
            return
        try:
            size = _snapshot_size(self.path)
            if size is None or size > MAX_SNAPSHOT_BYTES:
                return
            with self.path.open("rb") as file:
                raw = file.read(MAX_SNAPSHOT_BYTES + 1)
            if len(raw) > MAX_SNAPSHOT_BYTES:
                return
            loaded = strict_json(raw.decode("utf-8"))
            if (not isinstance(loaded, dict) or type(loaded.get("version")) is not int
                    or loaded["version"] != 1):
                return
        except (OSError, ValueError, OverflowError, RecursionError):
            self.data = self._fresh()
            return
        # A disk record cannot authenticate any player, task or action.
        self.data = self._fresh()
        count = sum(len(loaded[k]) for k in ("observations", "taskEvents")
                    if isinstance(loaded.get(k), list))
        journal = loaded.get("journal")
        if isinstance(journal, dict) and isinstance(journal.get("records"), list):
            count += len(journal["records"])
        self.data["historyQuarantine"] = {"status": "persisted-unverified", "records": count}
        self.data["sabotage"] = sabotage_awareness.unknown("persisted-unverified")
        self.data["game"]["mapSupported"] = False
        self.data["self"]["canMove"] = False
        self.data["mapProfile"] = None

    def save(self) -> None:
        if self.path is None:
            return
        self.data["journal"] = self.journal.diagnostic()
        self.data["updatedAt"] = now_seconds()
        encoder = json.JSONEncoder(ensure_ascii=False, indent=2, sort_keys=True, allow_nan=False)
        raw = bytearray()
        try:
            for part in encoder.iterencode(self.data):
                if len(part) > MAX_SNAPSHOT_BYTES - len(raw):
                    raise OSError("World snapshot exceeds 1 MiB")
                raw.extend(part.encode("utf-8"))
                if len(raw) > MAX_SNAPSHOT_BYTES:
                    raise OSError("World snapshot exceeds 1 MiB")
        except (TypeError, ValueError, OverflowError, RecursionError) as exc:
            raise OSError("Invalid world snapshot") from exc

        self.path.parent.mkdir(parents=True, exist_ok=True)
        _snapshot_size(self.path)
        # Close before replacing on Windows. A failed write leaves the last
        # complete export in place, with no shared staging filename.
        pending = None
        try:
            with tempfile.NamedTemporaryFile(dir=self.path.parent, prefix=".world-",
                                             suffix=".tmp", delete=False) as file:
                pending = Path(file.name)
                if file.write(raw) != len(raw):
                    raise OSError("Incomplete world snapshot")
                file.flush()
                os.fsync(file.fileno())
            os.replace(pending, self.path)
            pending = None
        finally:
            if pending is not None:
                pending.unlink(missing_ok=True)

    def add_observation(
        self,
        kind: str,
        detail: str,
        *,
        fact: bool = True,
        payload: dict[str, Any] | None = None,
    ) -> None:
        observations = list(self.data.setdefault("observations", []))
        observations.append(
            {
                "t": now_seconds(),
                "kind": kind,
                "detail": detail,
                "confidence": "observed" if fact else "inferred",
                "provenanceStatus": "unverified-diagnostic-only",
                "payload": payload or {},
            }
        )
        self.data["observations"] = observations[-MAX_OBSERVATIONS:]

    def observe_snapshot(
        self,
        state: dict[str, Any],
        tasks: dict[str, Any] | None = None,
        *,
        objective: str | None = None,
    ) -> None:
        self.scene.update(state)
        stamp = now_seconds()
        selected = self.profile if self.profile is not None else profile_for_state(state)
        if selected is not None and not selected.matches(state):
            selected = None
        bridge = state.get("bridge") if isinstance(state.get("bridge"), dict) else {}
        identity = selected.identity if selected is not None else None
        observed_game = state.get("game") if isinstance(state.get("game"), dict) else {}
        observed_map = observed_game.get("map") if isinstance(observed_game.get("map"), dict) else {}
        context = (identity, bridge.get("stateSession"),
                   observed_map.get("id") if type(observed_map.get("id")) is int else None,
                   observed_map.get("type") if isinstance(observed_map.get("type"), str) else None)
        if context != self._map_context:
            quarantine = self.data.get("historyQuarantine")
            self.data = self._fresh()
            if isinstance(quarantine, dict): self.data["historyQuarantine"] = quarantine
            self._sabotage_session = None
            self._sabotage_sequence = None
            self._map_context = context
            self._history_identity = None
            self._history_sequence = None
        role = state.get("role") if isinstance(state.get("role"), dict) else {}
        local = state.get("self") if isinstance(state.get("self"), dict) else {}
        capture = memory_provenance.capture_context(state, now=stamp)
        scope = {"context": list(context), "owner": capture.scope.owner if capture else None,
                 "player": local.get("id"), "round": role.get("roundContextToken"),
                 "role": list(capture.scope.role) if capture else None}
        observed_at = bridge.get("stateObservedAtUnixMs")
        sequence = bridge.get("stateSequence")
        fresh = (capture is not None and state.get("ready") is True and selected is not None
                 and type(local.get("id")) is int and 0 <= local["id"] <= 255
                 and isinstance(scope["owner"], str) and bool(scope["owner"])
                 and isinstance(bridge.get("stateSession"), str) and bool(bridge["stateSession"])
                 and type(observed_at) is int and -0.5 <= stamp - observed_at / 1000 <= 2
                 and type(sequence) is int and sequence > 0)
        if fresh and self._history_sequence is not None and sequence < self._history_sequence:
            fresh = False
        previous_scope = self._history_identity
        if previous_scope is not None and (previous_scope.get("context") != scope["context"] or previous_scope.get("player") != scope["player"] or previous_scope.get("round") != scope["round"] or previous_scope.get("owner") != scope["owner"] or previous_scope.get("role") != scope["role"]):
            self.data["observations"] = []
            self.data["taskEvents"] = []
            self.data["tasks"] = {}
            self.data["self"] = {}
        if fresh:
            self._history_identity = scope
            self._history_sequence = sequence
        # This is diagnostic scope only; it never authenticates old observations.
        self.data["historyScope"] = scope if fresh else None
        self.data["historySequence"] = sequence if fresh else None
        self.journal.observe(state, tasks, now=stamp)
        self._journal_state = state
        self.data["journal"] = self.journal.diagnostic()
        self.data["mapProfile"] = identity
        self_state = local
        game = observed_game
        map_state = game.get("map") if isinstance(game.get("map"), dict) else {}

        x = rounded(self_state.get("x"))
        y = rounded(self_state.get("y"))
        room = None
        room_distance = None
        if selected is not None and x is not None and y is not None:
            room, room_distance = nearest_room(x, y, profile=selected)

        previous_room = (self.data.get("self") or {}).get("room")
        previous_room_trusted = (self.data.get("self") or {}).get("observedSnapshotReady") is True
        self.data["self"] = {
            "x": x,
            "y": y,
            "room": room,
            "roomDistance": rounded(room_distance),
            "observedSnapshotReady": fresh,
            "alive": self_state.get("alive") if type(self_state.get("alive")) is bool else None,
            "canMove": selected is not None and self_state.get("canMove") is True,
            "role": self_state.get("role") or self_state.get("roleName"),
            "updatedAt": stamp,
        }
        self.data["game"] = {
            "started": game.get("started") if type(game.get("started")) is bool else None,
            "meeting": game.get("meeting") if type(game.get("meeting")) is bool else None,
            "map": map_state.get("type") or map_state.get("name"),
            "mapSupported": selected is not None,
            "mapProfile": identity,
            "updatedAt": stamp,
        }
        if objective:
            self.data["currentObjective"] = {
                "value": objective,
                "updatedAt": stamp,
            }
        if room and previous_room and room != previous_room:
            self.add_observation(
                "self_room_changed",
                f"Self moved from {previous_room} to {room}.",
                payload={"from": previous_room, "to": room},
                fact=fresh and previous_room_trusted,
            )

        facts = sabotage_awareness.summarize(state, now=stamp)
        bridge = state.get("bridge")
        bridge = bridge if isinstance(bridge, dict) else {}
        session = bridge.get("stateSession")
        sequence = bridge.get("stateSequence")
        if (session == self._sabotage_session and type(sequence) is int
                and self._sabotage_sequence is not None and sequence < self._sabotage_sequence):
            facts = sabotage_awareness.unknown("out-of-order")
        elif isinstance(session, str) and type(sequence) is int:
            self._sabotage_session = session
            self._sabotage_sequence = sequence
        # Always replace, including missing/unsupported snapshots. Never retain
        # an old active or inactive alert as a current fact.
        self.data["sabotage"] = facts

        self._observe_players(state, stamp, selected)
        if tasks is not None:
            self._observe_tasks(tasks, stamp, trusted=fresh)

    def _observe_players(self, state: dict[str, Any], stamp: float, selected: MapProfile | None) -> None:
        perception = state.get("perception") if isinstance(state.get("perception"), dict) else {}
        if not fair_view.player_view_available(state):
            self.data["players"] = {}
            self.data["observations"] = [item for item in self.data.get("observations", [])
                if isinstance(item, dict) and item.get("kind") not in ("player_room_changed", "body_seen")]
            return
        seen = fair_view.players(state)
        players = dict(self.data.setdefault("players", {}))
        for player in seen:
            player_id = str(player.get("id", "?"))
            x = rounded(player.get("x"))
            y = rounded(player.get("y"))
            room = None
            room_distance = None
            if selected is not None and x is not None and y is not None:
                room, room_distance = nearest_room(x, y, profile=selected)

            previous = dict(players.get(player_id) or {})
            previous_room = previous.get("lastSeenRoom")
            events = list(previous.get("events") or [])
            entry = {
                "id": player.get("id"),
                "name": player.get("name"),
                "alive": player.get("alive") if type(player.get("alive")) is bool else None,
                "lastSeenAt": stamp,
                "lastSeenX": x,
                "lastSeenY": y,
                "lastSeenRoom": room,
                "lastSeenRoomDistance": rounded(room_distance),
                "distance": rounded(player.get("distance")),
                "events": events[-MAX_PLAYER_EVENTS:],
            }
            if room and previous_room and room != previous_room:
                entry["events"].append(
                    {
                        "t": stamp,
                        "kind": "room_changed",
                        "from": previous_room,
                        "to": room,
                    }
                )
                entry["events"] = entry["events"][-MAX_PLAYER_EVENTS:]
                self.add_observation(
                    "player_room_changed",
                    f"{player.get('name') or player_id} moved from {previous_room} to {room}.",
                    payload={"playerId": player.get("id"), "from": previous_room, "to": room},
                )
            players[player_id] = entry
        self.data["players"] = players

    def _observe_tasks(self, tasks: dict[str, Any], stamp: float, *, trusted: bool = False) -> None:
        task_entries = dict(self.data.setdefault("tasks", {}))
        for task in tasks.get("items") or []:
            index = str(int(task.get("index", -1)))
            previous = dict(task_entries.get(index) or {})
            task_type = normalize_task_type(task)
            instance = task.get("instanceId")
            if (type(instance) is not int or instance == 0 or type(previous.get("instanceId")) is not int or previous.get("instanceId") == 0 or previous.get("taskType") != task_type or previous.get("instanceId") != instance):
                previous = {}
            step = int(task.get("step") or 0)
            complete = bool(task.get("complete"))
            room = task.get("room")
            entry = {
                "index": int(task.get("index", -1)),
                "taskType": task_type,
                "instanceId": instance,
                "observedSnapshotReady": trusted,
                "room": room,
                "startAt": task.get("startAt"),
                "step": step,
                "complete": complete,
                "updatedAt": stamp,
                "lastSolver": previous.get("lastSolver"),
                "failures": int(previous.get("failures", 0)),
            }
            if previous:
                before_complete = bool(previous.get("complete"))
                before_step = int(previous.get("step") or 0)
                if complete and not before_complete:
                    self.record_task_event(
                        int(task.get("index", -1)),
                        task_type,
                        "completed",
                        before_step=before_step,
                        after_step=step,
                        room=room,
                        observed_snapshot=trusted and previous.get("observedSnapshotReady") is True,
                    )
                elif step > before_step:
                    self.record_task_event(
                        int(task.get("index", -1)),
                        task_type,
                        "advanced",
                        before_step=before_step,
                        after_step=step,
                        room=room,
                        observed_snapshot=trusted and previous.get("observedSnapshotReady") is True,
                    )
            task_entries[index] = entry
        self.data["tasks"] = task_entries

    def record_task_attempt(
        self,
        task: dict[str, Any],
        *,
        solver: str,
        objective: str | None = None,
    ) -> None:
        index = int(task.get("index", -1))
        task_type = normalize_task_type(task)
        entry = dict(self.data.setdefault("tasks", {}).get(str(index)) or {})
        entry.update(
            {
                "index": index,
                "taskType": task_type,
                "room": task.get("room"),
                "step": int(task.get("step") or 0),
                "complete": bool(task.get("complete")),
                "lastSolver": solver,
                "lastAttemptAt": now_seconds(),
            }
        )
        self.data["tasks"][str(index)] = entry
        if objective:
            self.data["currentObjective"] = {
                "value": objective,
                "updatedAt": now_seconds(),
            }
        self.record_task_event(
            index,
            task_type,
            "attempted",
            before_step=int(task.get("step") or 0),
            after_step=None,
            room=task.get("room"),
            solver=solver,
        )

    def record_task_result(
        self,
        task_index: int,
        task_type: str,
        *,
        outcome: str,
        before_step: int | None,
        after_task: dict[str, Any] | None,
        exit_code: int,
    ) -> None:
        entry = dict(self.data.setdefault("tasks", {}).get(str(task_index)) or {})
        if outcome == "failed":
            entry["failures"] = int(entry.get("failures", 0)) + 1
        elif outcome in {"progressed", "completed", "pending"}:
            entry["failures"] = 0
        if after_task is not None:
            entry.update(
                {
                    "room": after_task.get("room"),
                    "step": int(after_task.get("step") or 0),
                    "complete": bool(after_task.get("complete")),
                }
            )
        entry["lastOutcome"] = outcome
        entry["lastExitCode"] = exit_code
        entry["updatedAt"] = now_seconds()
        self.data["tasks"][str(task_index)] = entry
        self.record_task_event(
            task_index,
            task_type,
            outcome,
            before_step=before_step,
            after_step=None if after_task is None else int(after_task.get("step") or 0),
            room=None if after_task is None else after_task.get("room"),
            exit_code=exit_code,
        )

    def record_task_event(
        self,
        index: int,
        task_type: str,
        outcome: str,
        *,
        before_step: int | None,
        after_step: int | None,
        room: object,
        solver: str | None = None,
        exit_code: int | None = None,
        observed_snapshot: bool = False,
    ) -> None:
        events = list(self.data.setdefault("taskEvents", []))
        events.append(
            {
                "t": now_seconds(),
                "index": index,
                "taskType": task_type,
                "outcome": outcome,
                "beforeStep": before_step,
                "afterStep": after_step,
                "room": room,
                "solver": solver,
                "exitCode": exit_code,
                "observedSnapshot": observed_snapshot,
                "provenanceStatus": "unverified-diagnostic-only",
            }
        )
        self.data["taskEvents"] = events[-MAX_TASK_EVENTS:]

    def social_context(self, state):
        """Internal scoped envelope; social_reasoning strips tokens before prompting."""
        return self.journal.envelope(state)

    def ingest_admitted_chat(self, batch, state, bridge_generation):
        """Consume a sealed review through the journal, never a raw OCR result."""
        accepted = self.journal.ingest_admitted_chat(batch, state, bridge_generation)
        if accepted:
            self.data['journal'] = self.journal.diagnostic()
        return accepted

    def ingest_admitted_actors(self, batch, state, bridge_generation):
        return self.journal.ingest_admitted_actors(batch,state,bridge_generation)

    def revoke_current_actors(self):
        self.journal.revoke_current_actors()

    def compact(self) -> dict[str, Any]:
        tasks = self.data.get("tasks") or {}
        memory = memory_provenance.project(self._journal_state or {},
            self.social_context(self._journal_state or {}))
        return {
            "self": self.data.get("self") or {},
            "game": self.data.get("game") or {},
            "currentObjective": self.data.get("currentObjective"),
            "mapProfile": self.data.get("mapProfile"),
            "anonymousScene": self.scene.prompt(),
            "sabotage": sabotage_awareness.current_facts(self.data.get("sabotage"), now=now_seconds()),
            "visibleOrRememberedPlayers": [],
            "legitimateMemory": memory,
            "incompleteTasks": [
                task
                for task in tasks.values()
                if not bool(task.get("complete"))
            ],
            "recentObservations": memory["recentOwnRoute"] + memory["publicEvents"],
            "recentTaskEvents": memory["recentOwnTaskProgress"],
        }


def read_live_snapshot() -> tuple[dict[str, Any], dict[str, Any]]:
    with socket.create_connection((HOST, BRIDGE_PORT), timeout=5) as sock:
        navigator = crew_ai.SkeldNavigator(sock)
        state, tasks, _ = crew_ai.task_state(navigator)
        return state, tasks


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description="Inspect local diagnostics. Saved observations cannot resume a controller session."
    )
    parser.add_argument("--path", type=Path, default=DEFAULT_PATH,
                        help="private diagnostic file, up to 1 MiB (default runtime/world_model.json)")
    parser.add_argument("--update", action="store_true", help="read live bridge state and update memory")
    parser.add_argument("--compact", action="store_true", help="print compact strategic context")
    parser.add_argument("--reset", action="store_true", help="reset the local world model file")
    return parser.parse_args()


def _save_diagnostic(model: WorldModel) -> None:
    try:
        model.save()
    except OSError:
        print("World snapshot not saved. Check the 1 MiB limit, disk space and write access "
              "to a private file without links.", file=sys.stderr)
        raise SystemExit(3) from None


def main() -> None:
    args = parse_args()
    model = WorldModel(args.path)
    if args.reset:
        model.data = model._fresh()
        _save_diagnostic(model)
    if args.update:
        try:
            state, tasks = read_live_snapshot()
        except OSError as exc:
            print(
                f"Bridge unavailable on {HOST}:{BRIDGE_PORT}; start Among Us/EHR bridge before --update. {exc}",
                file=sys.stderr,
            )
            if not args.compact:
                raise SystemExit(2) from exc
        else:
            model.observe_snapshot(state, tasks, objective="observe_live_state")
            _save_diagnostic(model)
    payload = model.compact() if args.compact else model.data
    print(json.dumps(payload, ensure_ascii=False, indent=2, sort_keys=True))


if __name__ == "__main__":
    main()
