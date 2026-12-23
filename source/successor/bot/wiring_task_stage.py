from __future__ import annotations

import math


from map_profiles import MapProfile, SKELD

# Historical Skeld data now lives in the immutable profile.
WIRING_PANEL_BY_ROOM = SKELD.wiring_panels
ROOM_ALIASES = SKELD.room_aliases

def _normalize(value: object) -> str:
    return "".join(
        ch.lower()
        for ch in str(value or "")
        if ch.isalnum()
    )


def _task_room(task: dict, profile: MapProfile) -> str | None:
    room = str(task.get("room") or "").strip().lower()
    if room in profile.wiring_panels:
        return room

    start_at = _normalize(task.get("startAt"))
    return profile.room_aliases.get(start_at)


def choose_wiring_stage_target(
    task: dict,
    candidates: list[dict],
    *, profile: MapProfile = SKELD,
) -> dict | None:
    """Choose the FixWiring console for the task's current semantic room.

    Do not choose the nearest wiring panel to the player: all six vanilla
    FixWiringConsole objects can advertise FixWiring for the same local task.
    """
    if _normalize(task.get("taskType")) != "fixwiring":
        return None

    room = _task_room(task, profile)
    if room is None:
        return None

    expected = profile.wiring_panels.get(room)
    if expected is None:
        return None

    pool = [
        candidate
        for candidate in candidates
        if _normalize(candidate.get("name")) == "fixwiringconsole"
        or "fixwiring"
        in {
            _normalize(value)
            for value in candidate.get("taskTypes") or []
        }
    ]

    if not pool:
        return None

    chosen = min(
        pool,
        key=lambda candidate: math.hypot(
            float(candidate.get("x", 0.0)) - expected[0],
            float(candidate.get("y", 0.0)) - expected[1],
        ),
    )

    error = math.hypot(
        float(chosen.get("x", 0.0)) - expected[0],
        float(chosen.get("y", 0.0)) - expected[1],
    )

    # The coordinates above are scene-stable for the tested Skeld build. A
    # large error means we're probably on another map/build; refuse instead of
    # silently selecting a wrong wiring panel.
    if error > 1.25:
        return None

    return chosen
