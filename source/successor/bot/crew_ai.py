from __future__ import annotations

# Script execution uses the diagnostic-only boundary before legacy imports.
# Imported functions retain their existing Session/test contracts.
if __name__ == "__main__":
    from legacy_cli_startup import launch
    raise SystemExit(launch("crew_ai"))

import argparse
import json
import math
import os
import socket
import sys
import time
from typing import Callable

import skeld_telemetry_retry  # noqa: F401 - installs state retry overlay
import body_awareness
import chat_awareness
import chat_reasoning
import sabotage_awareness
from execution_freshness import read_fresh_state
from skeld_navigation import ROOM_TARGETS, ROOM_ANCHORS, SkeldNavigator
from task_console_creep import creep_until_task_usable, matches_native_task_use
from direct_task_target import try_direct_task_target, navigate_task_room
from data_task_stage import choose_data_stage_target
from wiring_task_stage import choose_wiring_stage_target
from map_profiles import MapProfile, require_profile
from task_runtime import endpoint_command, check_cancelled

HOST = "127.0.0.1"
PORT = 47777
DEFAULT_TASK_ACTION_PORT = 47778
DEFAULT_TARGETED_TASK_ACTION_PORT = 47780
DEFAULT_REPORT_ACTION_PORT = body_awareness.DEFAULT_REPORT_ACTION_PORT
TASK_TELEMETRY_VERSION = 1
TASK_TARGET_TELEMETRY_VERSION = 1
TASK_CONSOLE_CATALOG_VERSION = 1
TASK_APPROACH_DISTANCE = 0.55
TARGETED_USE_MAX_DISTANCE = 0.55
SHIELD_TARGETED_USE_MAX_DISTANCE = 1.25
TASK_APPROACH_FAN_RADII = (0.55, 0.80, 1.05)
TASK_APPROACH_FAN_ANGLES_DEGREES = (0, 45, 90, 135, 180, 225, 270, 315)
TASK_APPROACH_FAN_TIMEOUT = 20.0


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description="Crewmate task awareness + exact task-console approach."
    )
    parser.add_argument("--tasks", action="store_true", help="list current local tasks and exit")
    parser.add_argument("--targets", action="store_true", help="list concrete task-console targets and exit")
    parser.add_argument("--catalog", action="store_true", help="list every scene task Console known to the bridge")
    parser.add_argument("--diagnostics", action="store_true", help="print tasks, matched targets, console catalog, and interaction")
    parser.add_argument("--sabotage", action="store_true", help="inspect read-only public Skeld sabotage alerts; unknown is not all-clear")
    parser.add_argument("--bodies", action="store_true", help="list visible dead bodies and report guard state")
    parser.add_argument("--chat", action="store_true", help="list recent lobby/meeting chat messages")
    parser.add_argument("--chat-decide", action="store_true", help="let Qwen decide whether to send one chat message")
    parser.add_argument("--chat-loop", action="store_true", help="watch public chat and let Qwen decide once after each new message")
    parser.add_argument("--send-chat", metavar="TEXT", help="send one explicit guarded lobby/meeting chat message")
    parser.add_argument("--report-body", action="store_true", help="request guarded report on the nearest reportable body")
    parser.add_argument("--interaction", action="store_true", help="show the current Use-button target and exit")
    parser.add_argument("--task", type=int, help="navigate to the exact console for one task index")
    parser.add_argument("--use", action="store_true", help="after navigation (or immediately), request guarded use_task")
    parser.add_argument("--watch", type=float, default=0.0, help="watch task/interaction state for N seconds")
    return parser.parse_args()


def task_state(navigator: SkeldNavigator) -> tuple[dict, dict, dict]:
    """Read a fully enriched bridge snapshot.

    BridgeServer publishes its base state first and Harmony postfixes append
    task/target/interaction telemetry immediately afterward. A client can
    occasionally land in that tiny publish window while navigation is polling
    quickly. Treat missing taskTelemetryVersion as a transient partial snapshot
    and retry briefly before declaring the bridge stale.
    """
    attempts = 8
    delay = 0.055
    last_state: dict = {}

    for attempt in range(attempts):
        state = navigator._require_skeld_state(require_movement=False)
        last_state = state
        bridge = state.get("bridge") or {}
        version = int(bridge.get("taskTelemetryVersion", 0))

        if version >= TASK_TELEMETRY_VERSION:
            interaction = dict(state.get("interaction") or {})
            identity = state.get("interactionIdentity") or {}
            if identity:
                interaction["_identity"] = identity
            return state, state.get("tasks") or {}, interaction

        if attempt + 1 < attempts:
            time.sleep(delay)

    bridge = last_state.get("bridge") or {}
    raise RuntimeError(
        "Task telemetry stayed missing after "
        f"{attempts} state reads over ~{(attempts - 1) * delay:.2f}s. "
        f"bridge={bridge}. Rebuild/relaunch only if this persists."
    )


def awareness_state(navigator: SkeldNavigator, *, required_field: str | None = None) -> tuple[dict, dict, dict]:
    attempts = 8
    delay = 0.055
    last_state: dict = {}

    for attempt in range(attempts):
        state = navigator.state()
        last_state = state
        bridge = state.get("bridge") or {}
        if (required_field is not None and state.get(required_field) is not None) or (
            required_field is None and (state.get("chat") is not None or int(bridge.get("telemetryVersion", 0)) >= 1)
        ):
            interaction = dict(state.get("interaction") or {})
            identity = state.get("interactionIdentity") or {}
            if identity:
                interaction["_identity"] = identity
            return state, state.get("tasks") or {}, interaction

        if attempt + 1 < attempts:
            time.sleep(delay)

    return last_state, last_state.get("tasks") or {}, dict(last_state.get("interaction") or {})


def wait_for_task_targets(
    navigator: SkeldNavigator,
    *,
    attempts: int = 8,
    delay: float = 0.055,
) -> tuple[dict, dict, dict]:
    last_state: dict = {}
    last_tasks: dict = {}
    last_interaction: dict = {}

    for attempt in range(attempts):
        state, tasks, interaction = task_state(navigator)
        last_state = state
        last_tasks = tasks
        last_interaction = interaction
        bridge = state.get("bridge") or {}
        version = int(bridge.get("taskTargetTelemetryVersion", 0))
        if version >= TASK_TARGET_TELEMETRY_VERSION:
            return state, tasks, interaction
        if attempt + 1 < attempts:
            time.sleep(delay)

    bridge = last_state.get("bridge") or {}
    raise RuntimeError(
        "Exact task-console telemetry is missing after retrying state reads. "
        f"bridge={bridge}. Rebuild the latest bridge and relaunch Among Us "
        "if targetVersion stays below 1."
    )


def require_task_targets(state: dict) -> dict:
    bridge = state.get("bridge") or {}
    version = int(bridge.get("taskTargetTelemetryVersion", 0))
    if version < TASK_TARGET_TELEMETRY_VERSION:
        raise RuntimeError(
            "Exact task-console telemetry is missing. Rebuild the latest bridge and relaunch Among Us."
        )
    return state.get("taskTargets") or {}


def require_task_console_catalog(state: dict) -> dict:
    bridge = state.get("bridge") or {}
    version = int(bridge.get("taskConsoleCatalogVersion", 0))
    if version < TASK_CONSOLE_CATALOG_VERSION:
        raise RuntimeError(
            "Task console catalog telemetry is missing. Rebuild the latest bridge and relaunch Among Us."
        )
    return state.get("taskConsoleCatalog") or {}


def print_tasks(tasks: dict) -> None:
    print(
        f"\nLocal tasks: total={int(tasks.get('total', 0))} "
        f"completed={int(tasks.get('completed', 0))} "
        f"incomplete={int(tasks.get('incomplete', 0))}"
    )
    items = list(tasks.get("items") or [])
    if not items:
        print("  (no task objects exposed for the local player)")
        return

    for item in items:
        index = int(item.get("index", -1))
        mark = "done" if bool(item.get("complete")) else "TODO"
        task_type = str(item.get("taskType") or item.get("runtimeType") or "unknown")
        room = item.get("room") or "?"
        start_at = item.get("startAt") or "?"
        step = item.get("step")
        max_step = item.get("maxStep")
        progress = ""
        if step is not None or max_step is not None:
            progress = f" step={step if step is not None else '?'}"
            if max_step is not None:
                progress += f"/{max_step}"
        print(
            f"  [{index:>2}] {mark:<4} {task_type:<24} "
            f"room={room:<15} startAt={start_at}{progress}"
        )


def print_targets(targets: dict) -> None:
    items = list(targets.get("items") or [])
    print(f"\nConcrete task targets: count={len(items)}")
    if not items:
        print("  (no matching Console objects found)")
        return

    for target in items:
        indexes = ",".join(str(v) for v in target.get("taskIndexes") or []) or "?"
        task_types = ",".join(str(v) for v in target.get("taskTypes") or []) or "?"
        print(
            f"  tasks=[{indexes:<5}] consoleId={target.get('consoleId')!s:<4} "
            f"world=({float(target.get('x', 0.0)):6.2f},{float(target.get('y', 0.0)):6.2f}) "
            f"distance={float(target.get('distance', 0.0)):5.2f} "
            f"name={target.get('name')!r} types=[{task_types}]"
        )
        hierarchy = target.get("hierarchy")
        if hierarchy:
            print(f"      hierarchy={hierarchy!r}")


def _normalize_name(value: object) -> str:
    return "".join(
        ch.lower()
        for ch in str(value or "")
        if ch.isalnum()
    )


def interaction_matches_task(
    interaction: dict,
    task_index: int,
    target: dict | None = None,
    *,
    task_instance_id: int | None = None,
) -> bool:
    return matches_native_task_use(interaction, target, task_index, task_instance_id)


def print_interaction(
    interaction: dict,
    expected_task_index: int | None = None,
) -> None:
    if not interaction.get("available"):
        print("\nCurrent interaction: none")
    else:
        print("\nCurrent interaction:")
        print(
            f"  type={interaction.get('runtimeType')!r} "
            f"name={interaction.get('name')!r} "
            f"distance={interaction.get('distance')}"
        )
        print(
            f"  taskLike={bool(interaction.get('taskLike'))} "
            f"taskMatchAnyIncomplete={bool(interaction.get('taskMatch'))} "
            f"taskTypes={list(interaction.get('taskTypes') or [])}"
        )

    identity = interaction.get("_identity") or {}
    if identity:
        print(
            f"  rawTarget={identity.get('rawName')!r} "
            f"matchedTaskIndexes={list(identity.get('matchedTaskIndexes') or [])} "
            f"identityMethod={identity.get('matchMethod')!r}"
        )
    native = interaction.get('nativeTaskUse') or {}
    print(f"  normalUseReady={native.get('available') is True} "
          f"nativeTaskIndex={native.get('taskIndex')} nativeTaskInstanceId={native.get('taskInstanceId')} "
          f"nativeConsole=({native.get('x')},{native.get('y')}) expectedTaskIndex={expected_task_index}")

    print(
        f"  lastUseResult={interaction.get('lastUseResult')!r} "
        f"lastUseSecondsAgo={interaction.get('lastUseSecondsAgo')}"
    )


def print_bodies(state: dict) -> None:
    bridge = state.get("bridge") or {}
    available = body_awareness.body_telemetry_available(state)
    print(
        "\nDead-body perception: "
        f"version={int(bridge.get('bodyTelemetryVersion', 0))} "
        f"reportPort={int(bridge.get('reportActionPort', DEFAULT_REPORT_ACTION_PORT))}"
    )
    if not available:
        print("  (body telemetry is missing; rebuild/relaunch the latest bridge)")
        return

    if not body_awareness.body_view_available(state):
        print("  (body visibility unavailable; an empty list does not mean no bodies)")
        return

    report = body_awareness.report_status(state)
    print(f"  canReport={report.get('canReport', 'unknown')}")

    items = body_awareness.bodies(state)
    print(f"  visibleBodies={len(items)}")
    if not items:
        print("  (no visible bodies)")
    for body in items:
        x, y, distance = (f"{body[key]:.2f}" if key in body else 'unknown'
                          for key in ('x', 'y', 'distance'))
        print(
            f"  parentId={body.get('parentId')} "
            f"world=({x},{y}) distance={distance} "
            f"lineOfSight={body['lineOfSight']} "
            f"reported={body['reported'] if type(body.get('reported')) is bool else 'unknown'} "
            f"reportable={body.get('reportable', 'unknown')}"
        )

    chosen, reason = body_awareness.choose_report_body(state)
    if chosen is None:
        print(f"  reportDecision=hold reason={reason!r}")
    else:
        print(
            "  reportDecision=report "
            f"parentId={chosen.get('parentId')} reason={reason!r}"
        )


def print_chat(state: dict, *, limit: int = 12) -> None:
    bridge = state.get("bridge") or {}
    snapshot = chat_awareness.chat_snapshot(state)
    print(
        "\nChat awareness: "
        f"version={int(bridge.get('chatTelemetryVersion', 0))} "
        f"available={bool(snapshot.get('available'))} "
        f"state={snapshot.get('state')!r} "
        f"context={chat_awareness.chat_context(state)!r} "
        f"totalSeen={int(snapshot.get('totalSeen', 0))}"
    )
    if not chat_awareness.chat_telemetry_available(state):
        print("  (chat telemetry is missing; rebuild/relaunch the latest bridge)")
        return

    messages = chat_awareness.chat_messages(state, limit=limit)
    if not messages:
        print("  (no chat messages observed yet)")
        return

    for message in messages:
        sender = message.get("senderName") or (
            f"player {message.get('senderId')}"
            if message.get("senderId") is not None
            else "system"
        )
        print(
            f"  #{int(message.get('seq', 0)):03d} "
            f"[{message.get('context') or '?'}] "
            f"{message.get('kind') or 'message'} "
            f"{console_text(sender)}: {console_text(message.get('text') or '')}"
        )


def console_text(value: object) -> str:
    text = str(value)
    encoding = sys.stdout.encoding or "utf-8"
    try:
        text.encode(encoding)
        return text
    except UnicodeEncodeError:
        return text.encode(encoding, errors="replace").decode(encoding)


def send_chat_action(state: dict, text: str, reader: Callable[[], dict], *, transport=None) -> dict:
    # Reuse the caller's state connection: the main bridge serves one client at
    # a time, so opening another state socket here would stall this controller.
    try:
        current = read_fresh_state(state, reader)
        payload = chat_reasoning.guarded_chat_payload(state, current, text)
        port = int((current.get("bridge") or {}).get("chatActionPort", chat_reasoning.CHAT_ACTION_PORT))
    except (OSError, RuntimeError, ValueError, TypeError) as exc:
        return {"ok": False, "result": "not-sent", "error": str(exc)}
    try:
        if transport is not None:
            return transport(port, payload)
        with socket.create_connection((HOST, port), timeout=5) as chat_sock:
            return chat_reasoning.send_chat(chat_sock, payload, port=port)
    except (OSError, RuntimeError, ValueError, TypeError) as exc:
        # The peer may already have queued or sent this message. Never retry an
        # uncertain transmission or describe it as accepted.
        return {"ok": False, "result": "unknown", "error": str(exc)}


def normalized_chat_text(text: object) -> str:
    return " ".join(str(text or "").lower().split())


def latest_chat_seq(state: dict) -> int:
    messages = chat_awareness.chat_messages(state)
    if not messages:
        return 0
    return max(int(message.get("seq", 0)) for message in messages)


def external_chat_since(state: dict, since_seq: int, local_sent_texts: set[str]) -> list[dict]:
    self_state = state.get("self") or {}
    local_id = self_state.get("id", self_state.get("playerId"))
    messages: list[dict] = []
    for message in chat_awareness.current_context_messages(state):
        if int(message.get("seq", 0)) <= int(since_seq):
            continue
        if str(message.get("kind") or "message") != "message":
            continue
        # Do not treat manual or automated messages from this client as fresh
        # prompts; only another player's public chat should wake Qwen.
        sender_id = message.get("senderId")
        if local_id is not None and sender_id is not None and str(sender_id) == str(local_id):
            continue
        sender = str(message.get("senderName") or "").lower()
        if "system message" in sender:
            continue
        text = normalized_chat_text(message.get("text"))
        # Sender identity, not matching text, identifies our own messages.
        # Another player may legitimately repeat something the bot said.
        if text:
            messages.append(message)
    return messages


def close_enough_for_targeted_use(
    state: dict,
    target: dict,
    task_index: int,
    *,
    max_distance: float = TARGETED_USE_MAX_DISTANCE,
) -> tuple[bool, float]:
    """Geometric planning hint only; never sufficient normal Use admission."""
    indexes = {
        int(value)
        for value in target.get("taskIndexes") or []
    }
    if indexes and int(task_index) not in indexes:
        return False, float("inf")

    self_state = state.get("self") or {}
    target_types = {
        _normalize_name(value)
        for value in target.get("taskTypes") or []
    }
    if "primeshields" in target_types:
        max_distance = max(max_distance, SHIELD_TARGETED_USE_MAX_DISTANCE)

    distance = math.hypot(
        float(target.get("x", 0.0)) - float(self_state.get("x", 0.0)),
        float(target.get("y", 0.0)) - float(self_state.get("y", 0.0)),
    )
    return distance <= max_distance, distance


def request_task_use(
    port: int,
    *,
    task_index: int | None = None,
    target: dict | None = None,
    targeted_port: int = DEFAULT_TARGETED_TASK_ACTION_PORT,
    reader: Callable[[], dict] | None = None,
) -> dict:
    endpoint = port
    command = {"action": "use_task"}
    if task_index is not None and target is not None:
        endpoint = targeted_port
        command.update(taskIndex=int(task_index), x=float(target["x"]),
                       y=float(target["y"]), name=str(target.get("name") or ""))
    return endpoint_command(HOST, endpoint, command, reader=reader, task_index=task_index)


def request_body_report(state: dict, *, port: int | None = None, reader=None, transport=None) -> dict:
    import uuid
    import action_transport
    if not body_awareness.legacy_report_profile(state):
        raise RuntimeError("report action unavailable for this bridge profile")
    version = state["bridge"]["version"]
    guard = state["bridge"].get("reportActionGuardVersion")
    if type(guard) is not int or guard not in (1, 2):
        raise RuntimeError("guarded report metadata unavailable")
    if reader is None:
        if guard == 2:
            raise RuntimeError("HUD input requires a persistent controller reader; use the session or navigator")
        from meeting_ai import read_state
        reader = read_state

    def report_reader():
        value = reader()
        if not body_awareness.legacy_report_profile(value):
            raise RuntimeError("report profile changed")
        current_guard = value["bridge"].get("reportActionGuardVersion")
        if value["bridge"]["version"] != version or type(current_guard) is not int or current_guard != guard:
            raise RuntimeError("report contract changed")
        return value

    if guard == 2:
        import hud_actions
        return hud_actions.request(state, "report", reader=report_reader, transport=transport, port=port)
    current = read_fresh_state(state, report_reader)
    before, after = state.get("role") or {}, current.get("role") or {}
    if not before.get("executionContextToken") or before.get("executionContextToken") != after.get("executionContextToken"):
        raise RuntimeError("report context changed")
    original, _ = body_awareness.choose_report_body(state)
    body, reason = body_awareness.choose_report_body(current)
    if (original is None or body is None or original.get("parentId") != body.get("parentId")
            or type(original.get("instanceId")) is not int or type(body.get("instanceId")) is not int
            or original.get("instanceId")!=body.get("instanceId")):
        raise RuntimeError("original report target is unavailable")
    bridge=current.get("bridge") or {}
    execution=current.get("taskExecution") or {}
    if type(bridge.get("reportActionGuardVersion")) is not int or bridge["reportActionGuardVersion"] != 1 or not execution.get("contextToken"):
        raise RuntimeError("guarded report metadata unavailable")
    payload=body_awareness.report_request_payload(original)
    payload.update(taskContextToken=execution["contextToken"],requestId=uuid.uuid4().hex,bodyInstanceId=original["instanceId"])
    endpoint=port if port is not None else int(bridge.get("reportActionPort",DEFAULT_REPORT_ACTION_PORT))
    return (transport or action_transport.request)(endpoint,payload)


def find_task(tasks: dict, index: int) -> dict:
    for item in tasks.get("items") or []:
        if int(item.get("index", -1)) == index:
            return item
    raise ValueError(f"No task with index {index}. Run --tasks first.")


def choose_task_target(state: dict, task: dict, *, profile: MapProfile | None = None) -> dict | None:
    profile = require_profile(state, profile)
    if task.get('taskType') == 'UploadData' and 'protocol' in (state.get('bridge') or {}):
        from data_task_stage import focused_target
        return focused_target(state, task)
    if task.get('taskType') == 'DivertPower' and 'protocol' in (state.get('bridge') or {}):
        from focused_task_support import power_target
        return power_target(state, task)
    if 'protocol' in (state.get('bridge') or {}):
        from focused_task_support import FIXED_STATIONS, fixed_target
        if task.get('taskType') in FIXED_STATIONS:
            return fixed_target(state, task)
    targets = list(require_task_targets(state).get("items") or [])
    task_index = int(task.get("index", -1))
    exact = [
        target
        for target in targets
        if task_index in [int(value) for value in target.get("taskIndexes") or []]
    ]

    if not exact:
        wanted = str(task.get("taskType") or "").lower()
        exact = [
            target
            for target in targets
            if any(str(value).lower() == wanted for value in target.get("taskTypes") or [])
        ]
    if not exact:
        return None

    if _normalize_name(task.get("taskType")) == "fixwiring":
        return choose_wiring_stage_target(task, exact, profile=profile)

    staged = choose_data_stage_target(state, task, exact, profile.anchors, profile=profile)
    if staged is not None:
        stage_name = "download" if int(task.get("step") or 0) <= 0 else "upload"
        print(
            f"  data-stage guard: step={task.get('step')} -> {stage_name} "
            f"console {staged.get('name')!r} at "
            f"({float(staged.get('x', 0.0)):.2f},{float(staged.get('y', 0.0)):.2f})"
        )
        return staged
    if _normalize_name(task.get("taskType")) == "uploaddata":
        return None

    room = str(task.get("room") or "").strip().lower()
    anchor = profile.anchors.get(room)
    if anchor is not None and len(exact) > 1:
        exact.sort(
            key=lambda target: math.hypot(
                float(target.get("x", 0.0)) - anchor[0],
                float(target.get("y", 0.0)) - anchor[1],
            )
        )
        return exact[0]

    self_state = state.get("self") or {}
    sx = float(self_state.get("x", 0.0))
    sy = float(self_state.get("y", 0.0))
    exact.sort(
        key=lambda target: math.hypot(
            float(target.get("x", 0.0)) - sx,
            float(target.get("y", 0.0)) - sy,
        )
    )
    return exact[0]


def print_console_catalog(catalog: dict) -> None:
    items = list(catalog.get("items") or [])
    print(f"\nScene task console catalog: count={len(items)}")
    if not items:
        print("  (no Console objects found)")
        return

    for item in items:
        type_matches = ",".join(str(v) for v in item.get("taskTypeMatchIndexes") or []) or "-"
        valid_matches = ",".join(str(v) for v in item.get("validConsoleIdMatchIndexes") or []) or "-"
        task_types = ",".join(str(v) for v in item.get("taskTypes") or []) or "-"
        room = item.get("roomGuess") or "?"
        print(
            f"  consoleId={item.get('consoleId')!s:<4} "
            f"room={room:<15} active={str(bool(item.get('active'))):<5} "
            f"world=({float(item.get('x', 0.0)):6.2f},{float(item.get('y', 0.0)):6.2f}) "
            f"distance={float(item.get('distance', 0.0)):5.2f} "
            f"typeMatches=[{type_matches}] validIdMatches=[{valid_matches}] "
            f"name={item.get('name')!r} types=[{task_types}]"
        )
        hierarchy = item.get("hierarchy")
        if hierarchy:
            print(f"      hierarchy={hierarchy!r}")


def approach_selected_task(navigator, task, selection_state):
    if getattr(navigator, '_fair_static_navigation', False) is True:
        return approach_task_console(navigator, task, selection_state=selection_state)
    return approach_task_console(navigator, task)


class ConsoleUnavailable(SystemExit):
    """Keep the standalone pending exit code while distinguishing a failed approach."""
    def __init__(self):
        super().__init__(75)


def approach_task_console(navigator: SkeldNavigator, task: dict, *, selection_state=None) -> dict | None:
    expected_index, expected_instance = task.get('index'), task.get('instanceId')
    if type(expected_index) is not int or expected_index < 0 or type(expected_instance) is not int:
        raise RuntimeError('Exact task identity is required for console approach.')
    check_cancelled()
    state, _, _ = task_state(navigator)
    target = choose_task_target(state, task, profile=navigator.profile)
    if target is None:
        print('No concrete matching task console is currently observed; task remains pending.')
        raise ConsoleUnavailable()
    values = [target.get('x'), target.get('y'), (state.get('self') or {}).get('x'), (state.get('self') or {}).get('y')]
    if any(type(v) not in (int, float) or not math.isfinite(v) for v in values):
        raise RuntimeError('Task approach geometry unavailable.')
    tx, ty, sx, sy = values
    dx, dy = sx-tx, sy-ty
    distance = math.hypot(dx, dy)
    approach = (tx+dx/distance*TASK_APPROACH_DISTANCE, ty+dy/distance*TASK_APPROACH_DISTANCE) if distance>1e-5 else (tx,ty)
    label = f"task-console:{task.get('taskType')}"
    static_route = getattr(navigator, '_fair_static_navigation', False) is True
    initial_identity = None
    from task_observation import task_navigation_guard
    guard_task = task_navigation_guard(task) if static_route else None
    last_order = None
    def check_order(snapshot):
        nonlocal last_order
        bridge = snapshot.get('bridge') if isinstance(snapshot, dict) else None
        seq = bridge.get('stateSequence') if isinstance(bridge, dict) else None
        stamp = bridge.get('stateObservedAtUnixMs') if isinstance(bridge, dict) else None
        if (type(seq) is not int or seq <= 0 or type(stamp) is not int
                or last_order is not None and (seq < last_order[0] or stamp < last_order[1])):
            raise RuntimeError('task approach observation regressed')
        last_order = (seq, stamp)
    def guard_approach(snapshot):
        from fair_navigation import _admit
        if _admit(navigator, snapshot) != initial_identity:
            raise RuntimeError('navigation context changed during task approach')
        guard_task(snapshot)
        check_order(snapshot)
    def read_state():
        sample = task_state(navigator)
        if static_route:
            guard_approach(sample[0])
        return sample
    def ready(interaction):
        return interaction_matches_task(interaction, expected_index, target, task_instance_id=expected_instance)
    stop_confirmed = False
    def settled_target(snapshot):
        nonlocal stop_confirmed
        # A native-ready HUD can precede the publication of the final stop.
        # Reuse the navigation handoff only for an explicitly active lease.
        # TaskRuntime still rechecks release and exact Use at prepare and send.
        if static_route and 'protocol' in snapshot['bridge'] and snapshot['bridge'].get('movementActive') is True:
            from fair_navigation import _stop_for_transition
            def check_console(sample):
                guard_approach(sample)
                if not ready(sample.get('interaction')):
                    raise ConsoleUnavailable()
            deadline = time.monotonic() + 1.5
            _stop_for_transition(navigator, snapshot, initial_identity, 'task Use',
                                 deadline=deadline, state_guard=check_console)
            if time.monotonic() >= deadline:
                raise ConsoleUnavailable()
            stop_confirmed = True
        return target
    print(f"Exact task console: id={target.get('consoleId')} name={target.get('name')!r} world=({tx:.2f},{ty:.2f}) currentDistance={distance:.2f}")
    try:
        if static_route:
            from fair_navigation import _admit
            initial_identity = _admit(navigator, selection_state, historical_identity=True) if selection_state is not None else _admit(navigator, state)
            if selection_state is not None:
                guard_task(selection_state)
                check_order(selection_state)
                if _admit(navigator, state) != initial_identity:
                    raise RuntimeError('navigation context changed before task approach')
            guard_task(state)
            check_order(state)
        current, _, interaction = read_state()
        if ready(interaction):
            return settled_target(current)
        check_cancelled()
        precision = {}
        if static_route:
            # Public floor intent only. Arrival/distance never authorize Use;
            # the existing fresh native HUD/task checks remain required.
            hint = navigator.profile.console_approach(task.get('taskType'), (tx, ty), TASK_APPROACH_DISTANCE)
            if hint is not None:
                approach = hint
                precision = {'waypoint_radius': .08}
        try:
            if static_route:
                navigator._navigate_world_target(approach, label, state_guard=guard_approach, **precision)
            else:
                navigator._navigate_world_target(approach, label)
        except RuntimeError as exc:
            if static_route:
                raise
            # Refresh outside the movement exception before trying a different
            # position, so ended phases/cancellation are never swallowed.
            check_cancelled()
            read_state()
            print(f'  exact route unavailable: {exc}; checking bounded alternate positions')
        current, _, interaction = read_state()
        if ready(interaction):
            return settled_target(current)
        usable, distance, reason = creep_until_task_usable(
            navigator, target, read_state, expected_task_index=expected_index,
            expected_task_instance_id=expected_instance)
        print(f'  final task approach: usable={usable} consoleDistance={distance:.2f} reason={reason}')
        # Re-read actual native HUD state. Neither a historical ready sample nor
        # any distance-only return from a positioning helper authorizes Use.
        current, _, interaction = read_state()
        if not ready(interaction):
            try_alternate_task_approaches(navigator, target, expected_index, read_state, label,
                                          expected_task_instance_id=expected_instance,
                                          state_guard=guard_approach if static_route else None)
            current, _, interaction = read_state()
        print_interaction(interaction, expected_task_index=expected_index)
        if not ready(interaction):
            print('Exact native HUD task target is not ready after bounded positioning; task remains pending and no Use was sent.')
            raise ConsoleUnavailable()
        return settled_target(current)
    finally:
        if not stop_confirmed:
            navigator.stop()


def try_alternate_task_approaches(
    navigator: SkeldNavigator,
    target: dict,
    expected_index: int,
    read_state,
    label: str,
    *,
    expected_task_instance_id: int | None = None,
    state_guard=None,
) -> bool:
    tx, ty = target.get('x'), target.get('y')
    if any(type(v) not in (int,float) or not math.isfinite(v) for v in (tx,ty)):
        raise RuntimeError('Task console coordinates unavailable.')
    deadline = time.monotonic()+TASK_APPROACH_FAN_TIMEOUT
    def ready(interaction):
        return interaction_matches_task(interaction, expected_index, target,
                                        task_instance_id=expected_task_instance_id)
    try:
        for radius in TASK_APPROACH_FAN_RADII:
            for degrees in TASK_APPROACH_FAN_ANGLES_DEGREES:
                check_cancelled()
                if time.monotonic() >= deadline:
                    return False
                _, _, interaction = read_state()
                if ready(interaction):
                    return True
                radians = math.radians(degrees)
                point = (tx+math.cos(radians)*radius,ty+math.sin(radians)*radius)
                try:
                    # Each leg retains navigator collision/time/generation
                    # bounds. Disable its optional route replay for this fan.
                    if state_guard is not None:
                        navigator._navigate_world_target(point,f'{label}:fan{degrees}',retry=False,
                                                         state_guard=state_guard)
                    else:
                        navigator._navigate_world_target(point,f'{label}:fan{degrees}',retry=False)
                except RuntimeError as exc:
                    if getattr(navigator, '_fair_static_navigation', False) is True:
                        raise
                    check_cancelled()
                    read_state()
                    print(f'    alternate approach {degrees}deg blocked: {exc}')
                    continue
                check_cancelled()
                if time.monotonic() >= deadline:
                    return False
                _, _, interaction = read_state()
                if ready(interaction):
                    return True
                usable, distance, reason = creep_until_task_usable(
                    navigator,target,read_state,expected_task_index=expected_index,
                    expected_task_instance_id=expected_task_instance_id,deadline=deadline)
                print(f'    alternate approach {degrees}deg radius={radius:.2f}: usable={usable} consoleDistance={distance:.2f} reason={reason}')
                _, _, interaction = read_state()
                if ready(interaction):
                    return True
        return False
    finally:
        navigator.stop()


def watch(navigator: SkeldNavigator, seconds: float) -> None:
    deadline = time.monotonic() + seconds
    previous: str | None = None
    while time.monotonic() < deadline:
        state, tasks, interaction = task_state(navigator)
        targets = state.get("taskTargets") or {}
        summary = json.dumps(
            {
                "completed": tasks.get("completed"),
                "incomplete": tasks.get("incomplete"),
                "items": [
                    {
                        "index": item.get("index"),
                        "taskType": item.get("taskType"),
                        "complete": item.get("complete"),
                        "step": item.get("step"),
                        "room": item.get("room"),
                    }
                    for item in tasks.get("items") or []
                ],
                "targetCount": targets.get("count"),
                "interaction": {
                    "type": interaction.get("runtimeType"),
                    "taskMatch": interaction.get("taskMatch"),
                    "lastUseResult": interaction.get("lastUseResult"),
                },
            },
            sort_keys=True,
        )
        if summary != previous:
            print_tasks(tasks)
            if int((state.get("bridge") or {}).get("taskTargetTelemetryVersion", 0)) >= 1:
                print_targets(targets)
            print_interaction(interaction)
            previous = summary
        time.sleep(0.35)


def main() -> None:
    args = parse_args()
    print(f"Connecting to EHR AI Bridge at {HOST}:{PORT}...")

    with socket.create_connection((HOST, PORT), timeout=5) as sock:
        print("Connected.")
        navigator = SkeldNavigator(sock)
        awareness_only = bool(getattr(args, "sabotage", False) or getattr(args, "diagnostics", False) or args.chat or args.chat_decide or args.chat_loop or args.send_chat is not None or args.bodies or args.report_body)
        if awareness_only:
            if getattr(args, "sabotage", False) or getattr(args, "diagnostics", False):
                state, tasks, interaction = awareness_state(navigator, required_field="sabotage")
            else:
                state, tasks, interaction = awareness_state(navigator)
        else:
            try:
                state, tasks, interaction = task_state(navigator)
            except RuntimeError as exc:
                if args.diagnostics and "meeting is active" in str(exc):
                    state, tasks, interaction = awareness_state(navigator)
                else:
                    raise
        bridge = state.get("bridge") or {}
        print(
            f"Live task telemetry: version={int(bridge.get('taskTelemetryVersion', 0))} "
            f"targetVersion={int(bridge.get('taskTargetTelemetryVersion', 0))} "
            f"catalogVersion={int(bridge.get('taskConsoleCatalogVersion', 0))} "
            f"bodyVersion={int(bridge.get('bodyTelemetryVersion', 0))} "
            f"chatVersion={int(bridge.get('chatTelemetryVersion', 0))} "
            f"actionPort={int(bridge.get('taskActionPort', DEFAULT_TASK_ACTION_PORT))} "
            f"chatActionPort={int(bridge.get('chatActionPort', chat_reasoning.CHAT_ACTION_PORT))}"
        )

        if getattr(args, "sabotage", False):
            sabotage_awareness.print_status(state)
            return
        if args.tasks:
            print_tasks(tasks)
            return
        if args.targets:
            print_targets(require_task_targets(state))
            return
        if args.catalog:
            print_console_catalog(require_task_console_catalog(state))
            return
        if args.bodies:
            print_bodies(state)
            return
        if args.chat:
            print_chat(state)
            return
        if args.chat_loop:
            poll_interval = max(0.5, float(os.environ.get("EHR_CHAT_POLL_INTERVAL", "2")))
            cursor = chat_awareness.ChatCursor(state)
            print(
                f"\nQwen chat loop started (event-driven, poll={poll_interval:g}s). "
                "Press Ctrl+C to stop."
            )
            try:
                while True:
                    current, _, _ = awareness_state(navigator)
                    context = chat_awareness.chat_context(current)
                    since_seq = cursor.observe(current)
                    if since_seq is None:
                        time.sleep(poll_interval)
                        continue
                    trigger_messages = external_chat_since(current, since_seq, set())
                    if not trigger_messages:
                        cursor.consume(current)
                        time.sleep(poll_interval)
                        continue

                    trigger_preview = "; ".join(
                        f"{message.get('senderName') or 'player'}: {message.get('text') or ''}"
                        for message in trigger_messages[-3:]
                    )
                    print(f"Chat trigger: {console_text(trigger_preview)}")
                    current["chatTrigger"] = {
                        "reason": "new-public-chat",
                        "messages": [
                            {
                                "seq": int(message.get("seq", 0)),
                                "senderName": message.get("senderName") or "",
                                "text": message.get("text") or "",
                                "context": message.get("context") or context,
                            }
                            for message in trigger_messages[-4:]
                        ],
                    }
                    proposal = chat_reasoning.choose_message(current)
                    message = proposal.get("message")
                    send = bool(proposal.get("send")) and bool(message)
                    print(f"Chat decision: send={send} message={message!r} reason={proposal.get('reason')!r}")
                    if send:
                        rejection = chat_reasoning.chat_send_guard(current, str(message))
                        if rejection:
                            print(f"  Chat send rejected before transmission: {rejection}")
                        else:
                            ack = send_chat_action(current, str(message), lambda: awareness_state(navigator)[0])
                            print(f"  Chat send ACK: {ack}")
                    # New messages seen only during the send refresh remain
                    # unread and trigger the next model decision.
                    cursor.consume(current)
                    time.sleep(poll_interval)
            except KeyboardInterrupt:
                print("\nQwen chat loop stopped.")
            return
        if args.chat_decide:
            proposal = chat_reasoning.choose_message(state)
            if proposal.get("message"):
                print(f"\nChat decision: send={bool(proposal.get('send'))} message={proposal['message']}")
                print(f"  reason={proposal.get('reason')!r}")
                if proposal.get("send"):
                    rejection = chat_reasoning.chat_send_guard(state, str(proposal["message"]))
                    if rejection:
                        print(f"  Chat send rejected before transmission: {rejection}")
                    else:
                        print(f"  Chat send ACK: {send_chat_action(state, str(proposal['message']), lambda: awareness_state(navigator)[0])}")
            else:
                print(f"\nChat proposal: no-send reason={proposal.get('reason')!r}")
            if args.send_chat is not None:
                rejection = chat_reasoning.chat_send_guard(state, args.send_chat)
                if rejection:
                    print(f"  Chat send rejected before transmission: {rejection}")
                else:
                    print(f"  Chat send ACK: {send_chat_action(state, args.send_chat, lambda: awareness_state(navigator)[0])}")
            return
        if args.send_chat is not None:
            rejection = chat_reasoning.chat_send_guard(state, args.send_chat)
            if rejection:
                print(f"\nChat send rejected before transmission: {rejection}")
            else:
                print(f"\nChat send ACK: {send_chat_action(state, args.send_chat, lambda: awareness_state(navigator)[0])}")
            return
        if args.diagnostics:
            sabotage_awareness.print_status(state)
            print_tasks(tasks)
            if int(bridge.get("taskTargetTelemetryVersion", 0)) >= TASK_TARGET_TELEMETRY_VERSION:
                print_targets(state.get("taskTargets") or {})
            if int(bridge.get("taskConsoleCatalogVersion", 0)) >= TASK_CONSOLE_CATALOG_VERSION:
                print_console_catalog(state.get("taskConsoleCatalog") or {})
            print_bodies(state)
            print_chat(state)
            print_interaction(interaction)
            return
        if args.interaction:
            print_interaction(interaction)
            return

        active_target = None

        if args.task is not None:
            require_task_targets(state)
            item = find_task(tasks, args.task)
            if bool(item.get("complete")):
                raise SystemExit(f"Task {args.task} is already complete.")
            room = item.get("room")
            if not room:
                raise SystemExit(
                    f"Task {args.task} has no semantic room yet. "
                    f"taskType={item.get('taskType')!r}, startAt={item.get('startAt')!r}. "
                    "Paste the --tasks output so this task type can be mapped."
                )
            if room not in navigator.profile.gateways:
                raise SystemExit(f"Task {args.task} mapped to unsupported Skeld room {room!r}.")

            print(
                f"\nTask {args.task}: {item.get('taskType')} -> room={room}; "
                "preferring the exact task console over the semantic room route."
            )

            direct_target = choose_task_target(state, item, profile=navigator.profile)
            direct_ok = False
            if direct_target is not None:
                direct_ok = try_direct_task_target(
                    navigator,
                    state,
                    item,
                    direct_target,
                    stand_off=TASK_APPROACH_DISTANCE,
                )

            if not direct_ok:
                navigate_task_room(navigator, str(room), state, item)

            active_target = approach_selected_task(navigator, item, state)
            state, tasks, interaction = task_state(navigator)
            bridge = state.get("bridge") or bridge

        if args.use:
            action_port = int(
                bridge.get("taskActionPort", DEFAULT_TASK_ACTION_PORT)
            )
            targeted_port = int(
                bridge.get(
                    "targetedTaskActionPort",
                    DEFAULT_TARGETED_TASK_ACTION_PORT,
                )
            )

            if args.task is not None and active_target is not None:
                print(
                    f"\nRequesting targeted use_task for task {args.task} "
                    f"on 127.0.0.1:{targeted_port}..."
                )
                ack = request_task_use(
                    action_port,
                    task_index=args.task,
                    target=active_target,
                    targeted_port=targeted_port,
                    reader=navigator.state,
                )
            else:
                print(
                    f"\nRequesting legacy guarded use_task "
                    f"on 127.0.0.1:{action_port}..."
                )
                ack = request_task_use(action_port, reader=navigator.state)

            print(f"Task action ACK: {ack}")
            time.sleep(0.20)
            _, tasks, interaction = task_state(navigator)
            print_interaction(
                interaction,
                expected_task_index=args.task,
            )

        if args.report_body:
            print_bodies(state)
            print("\nRequesting guarded body report...")
            try:
                ack = request_body_report(state, reader=navigator.state)
            except RuntimeError as exc:
                raise SystemExit(str(exc)) from exc
            print(f"Body report ACK: {ack}")
            time.sleep(0.20)
            try:
                state, _, _ = task_state(navigator)
            except RuntimeError as exc:
                if "meeting is active" not in str(exc):
                    raise
                print("Body report completed; meeting is active.")
            else:
                print_bodies(state)

        if args.watch > 0:
            print(f"\nWatching task state for {args.watch:.1f}s...")
            watch(navigator, args.watch)

        if args.task is None and not args.use and args.watch <= 0:
            print_tasks(tasks)
            if int(bridge.get("taskTargetTelemetryVersion", 0)) >= 1:
                print_targets(state.get("taskTargets") or {})
            print_chat(state)
            print_interaction(interaction)
            print(
                "\nUse --task <index> to route to the exact console, "
                "or --task <index> --use to approach and open it."
            )
