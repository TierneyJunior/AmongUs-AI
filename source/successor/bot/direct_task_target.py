from __future__ import annotations

import math
import copy


DIRECT_LOCAL_DISTANCE_LIMIT = 8.5


def selected_task_guard(navigator, state, task):
    from fair_navigation import _admit
    from task_observation import task_navigation_guard
    task_guard = task_navigation_guard(task)
    state = copy.deepcopy(state)
    original_identity = []
    last_order = []
    def guard(snapshot):
        if not original_identity:
            identity = _admit(navigator, state)
            task_guard(state)
            original_identity.append(identity)
            bridge = state['bridge']
            last_order.append((bridge['stateSequence'], bridge['stateObservedAtUnixMs']))
        if _admit(navigator, snapshot) != original_identity[0]:
            raise RuntimeError('navigation context changed during task route')
        task_guard(snapshot)
        bridge = snapshot['bridge']
        order = (bridge['stateSequence'], bridge['stateObservedAtUnixMs'])
        if order[0] < last_order[0][0] or order[1] < last_order[0][1]:
            raise RuntimeError('task route observation regressed')
        last_order[0] = order
    return guard


def navigate_task_room(navigator, room, state, task):
    if getattr(navigator, '_fair_static_navigation', False) is True:
        guard = selected_task_guard(navigator, state, task)
        return navigator.navigate_room(room, state_guard=guard)
    return navigator.navigate_room(room)


def console_approach_point(
    state: dict,
    target: dict,
    stand_off: float = 0.55,
) -> tuple[float, float]:
    self_state = state["self"]
    sx = float(self_state["x"])
    sy = float(self_state["y"])
    tx = float(target["x"])
    ty = float(target["y"])

    dx = sx - tx
    dy = sy - ty
    distance = math.hypot(dx, dy)
    if distance <= 1e-5:
        return tx, ty

    return (
        tx + dx / distance * stand_off,
        ty + dy / distance * stand_off,
    )


def try_direct_task_target(
    navigator,
    state: dict,
    task: dict,
    target: dict,
    *,
    stand_off: float = 0.55,
) -> bool:
    approach = console_approach_point(
        state,
        target,
        stand_off=stand_off,
    )

    tx = float(target["x"])
    ty = float(target["y"])
    self_state = state["self"]
    sx = float(self_state["x"])
    sy = float(self_state["y"])
    straight_distance = math.hypot(tx - sx, ty - sy)

    print(
        f"Direct exact-console check: task={task.get('taskType')} "
        f"console=({tx:.2f},{ty:.2f}) "
        f"straightDistance={straight_distance:.2f}"
    )

    if straight_distance > DIRECT_LOCAL_DISTANCE_LIMIT:
        print(
            f"  console is outside the local direct-route envelope "
            f"({DIRECT_LOCAL_DISTANCE_LIMIT:.1f}); "
            "using semantic corridor routing immediately"
        )
        return False

    static_route = getattr(navigator, '_fair_static_navigation', False) is True
    if static_route:
        guard = selected_task_guard(navigator, state, task)
        navigator._navigate_world_target(approach, f"task-console:{task.get('taskType')}",
                                         state_guard=guard)
        return True

    try:
        navigator._navigate_world_target(
            approach,
            f"task-console:{task.get('taskType')}",
        )
        return True
    except RuntimeError as exc:
        print(
            f"  direct exact-console route unavailable: {exc}\n"
            "  falling back to semantic room navigation"
        )
        navigator.invalidate_cache()
        return False
