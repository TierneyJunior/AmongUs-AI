from __future__ import annotations

import math

MAX_ROOM_STAGE_DISTANCE = 6.5
from map_profiles import SKELD, MapProfile

# Legacy exports; selection reads the bound profile instead.
ROOM_STAGE_DISTANCE_OVERRIDES = SKELD.stage_distance_overrides
ROOM_HIERARCHY_TOKENS = SKELD.hierarchy_tokens


def focused_target(state, task):
    """Match one Skeld station. The bridge can attach every station to one task."""
    if (not isinstance(task, dict) or task.get('taskType') != 'UploadData'
            or task.get('complete') is not False
            or type(task.get('index')) is not int or task['index'] < 0
            or type(task.get('instanceId')) is not int or not task['instanceId']
            or type(task.get('maxStep')) is not int or task['maxStep'] != 2
            or type(task.get('step')) is not int or task['step'] not in (0, 1)
            or type(task.get('room')) is not str or task['room'] not in SKELD.hierarchy_tokens
            or task['step'] == 0 and task['room'] == SKELD.upload_room):
        return None
    version = (state.get('bridge') or {}).get('taskTargetTelemetryVersion')
    catalog = state.get('taskTargets')
    items = catalog.get('items') if isinstance(catalog, dict) else None
    valid = task.get('validConsoleIds', [])
    if (type(version) is not int or version != 1 or not isinstance(items, list)
            or catalog.get('available') is not True or type(catalog.get('count')) is not int
            or catalog['count'] != len(items) or not isinstance(valid, list)
            or any(type(i) is not int for i in valid)):
        return None

    room = SKELD.task_destination(task)
    section = SKELD.hierarchy_tokens[room]
    anchor = SKELD.anchors[room]
    limit = SKELD.stage_distance_overrides.get(room, MAX_ROOM_STAGE_DISTANCE)
    chosen = None
    for target in items:
        if not isinstance(target, dict):
            continue
        name, path = target.get('name'), target.get('hierarchy')
        indexes, types = target.get('taskIndexes'), target.get('taskTypes')
        cafeteria = name == 'DataConsole' and room == 'cafeteria' and task['step'] == 0
        if (type(name) is not str or (not cafeteria and name.casefold() != 'uploaddataconsole')
                or type(path) is not str or section not in path.casefold()
                or not isinstance(indexes, list) or task['index'] not in indexes):
            continue
        if cafeteria:
            # Only a current native match in taskTargets can bind this alias.
            # A static console, a nearby HUD button or an old assignment cannot.
            instance = target.get('dataDownloadInstanceId')
            if (type(instance) is not int or instance != task['instanceId']
                    or indexes != [task['index']] or types != ['UploadData']
                    or '/Cafeteria/' not in path or not path.endswith('/DataConsole/')):
                return None
        path = path.casefold()
        console_id = target.get('consoleId')
        if (chosen is not None or any(type(i) is not int for i in indexes)
                or indexes.count(task['index']) != 1
                or not isinstance(types, list) or 'UploadData' not in types
                or any(other != section and other in path for other in SKELD.hierarchy_tokens.values())
                or console_id is not None and type(console_id) is not int
                or valid and console_id not in valid):
            return None
        x, y, distance = target.get('x'), target.get('y'), target.get('distance', 0)
        try:
            if (any(type(v) not in (int, float) or not math.isfinite(v) for v in (x, y, distance))
                    or distance < 0 or math.dist((x, y), anchor) > limit):
                return None
        except OverflowError:
            return None
        chosen = target
    return chosen


def focused_binding(state, task):
    target = focused_target(state, task)
    if target is not None:
        return (task['index'], task['instanceId'], task['step'], task['room'],
                target.get('consoleId'), target['name'], target['hierarchy'], target['x'], target['y'])
    return None


def _is_upload_console(target: dict) -> bool:
    name = str(target.get("name") or "").lower()
    types = {
        "".join(ch.lower() for ch in str(value) if ch.isalnum())
        for value in target.get("taskTypes") or []
    }
    return "uploaddataconsole" in name or "uploaddata" in types


def choose_data_stage_target(
    state: dict,
    task: dict,
    candidates: list[dict],
    room_anchors: dict[str, tuple[float, float]],
    *, profile: MapProfile = SKELD,
) -> dict | None:
    """Choose UploadData console by room/stage for Among Us v17.3s.

    In this build, both the initial download stations and the final upload
    station are scene objects named UploadDataConsole.
    """
    if str(task.get("taskType") or "").lower() != "uploaddata":
        return None

    pool = [target for target in candidates if _is_upload_console(target)]
    if not pool:
        return None

    step = int(task.get("step") or 0)
    start_room = str(task.get("room") or "")

    desired_room = profile.task_destination(task)
    anchor = room_anchors.get(desired_room)

    if anchor is None:
        return None

    valid_console_ids = {
        int(value)
        for value in task.get("validConsoleIds") or []
        if value is not None
    }
    matched_valid_console_id = False
    if valid_console_ids:
        id_matches = [
            target
            for target in pool
            if target.get("consoleId") is not None
            and int(target.get("consoleId")) in valid_console_ids
        ]
        if id_matches:
            pool = id_matches
            matched_valid_console_id = True

    hierarchy_token = profile.hierarchy_tokens.get(desired_room)
    matched_hierarchy = False
    matched_token = None
    if hierarchy_token:
        room_matches = [
            target
            for target in pool
            if hierarchy_token
            in str(target.get("hierarchy") or "").lower()
        ]
        if room_matches:
            pool = room_matches
            matched_hierarchy = True
            if matched_token is None:
                matched_token = hierarchy_token

    pool.sort(
        key=lambda target: math.hypot(
            float(target.get("x", 0.0)) - anchor[0],
            float(target.get("y", 0.0)) - anchor[1],
        )
    )
    chosen = pool[0]
    chosen_distance = math.hypot(
        float(chosen.get("x", 0.0)) - anchor[0],
        float(chosen.get("y", 0.0)) - anchor[1],
    )

    stage = "download" if step <= 0 else "upload"
    max_distance = MAX_ROOM_STAGE_DISTANCE
    if matched_hierarchy:
        max_distance = profile.stage_distance_overrides.get(
            desired_room,
            MAX_ROOM_STAGE_DISTANCE,
        )

    if chosen_distance > max_distance:
        print(
            f"  data-stage guard: step={step} stage={stage} "
            f"desiredRoom={desired_room} has no plausible UploadDataConsole "
            f"(nearest is {chosen_distance:.2f} away at "
            f"({float(chosen.get('x', 0.0)):.2f},"
            f"{float(chosen.get('y', 0.0)):.2f}) "
            f"hierarchy={chosen.get('hierarchy')!r})"
        )
        return None

    print(
        f"  data-stage guard: step={step} stage={stage} "
        f"desiredRoom={desired_room} -> {chosen.get('name')!r} "
        f"at ({float(chosen.get('x', 0.0)):.2f},"
        f"{float(chosen.get('y', 0.0)):.2f}) "
        f"distanceFromAnchor={chosen_distance:.2f} "
        f"hierarchyMatch={matched_hierarchy} "
        f"hierarchyToken={matched_token or '?'} "
        f"validConsoleIdMatch={matched_valid_console_id}"
    )
    return chosen
