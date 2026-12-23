from __future__ import annotations

"""Historical collision-graph selectors, with no production execution overlay.

Current movement uses fair_navigation static profile hints and own feedback.
These pure selectors remain for offline historical regression coverage only.
"""

import copy
import json
import math
import time

from navigation import NavGraph
from execution_freshness import read_fresh_state
from bridge_compatibility import navigation_cache_identity
import skeld_route_layout_v5

_INSTALLED = False

DEGENERATE_NODE_LIMIT = 4
SCAN_RECOVERY_ATTEMPTS = 8
SCAN_RECOVERY_DELAY = 0.14
ESCAPE_PULSE_SECONDS = 0.30
ESCAPE_PULSE_STEP_SECONDS = 0.06

# A semantic seed is considered locally resolved when a safe reachable cell is
# within this radius. If not, v5 walks to the safest frontier cell that makes
# progress toward the seed, rescans, and continues.
SEMANTIC_SNAP_RADIUS = 2.10
SEMANTIC_HOPS = 7
SCAN_RECENTER_FRACTION = 0.72
SEMANTIC_FORCED_RECENTERS = 2
SEMANTIC_PROGRESS_EPSILON = 0.30
FRONTIER_MIN_DEGREE = 2

INTERNAL_BLOCK_REPLANS = 8


class _BlockedPathNode(RuntimeError):
    def __init__(self, key: tuple[int, int], distance: float):
        super().__init__(
            f"blocked intermediate nav node {key}; distance={distance:.3f}"
        )
        self.key = key
        self.distance = distance


def _degree(node) -> int:
    return int(node.mask).bit_count()


def _reachable_keys(graph, start, *, blocked=None):
    """Follow actual directed scan edges after local collision vetoes.

    A cell's presence (or original mask degree) does not prove it remains
    reachable after another cell is removed. No scan or movement is issued.
    """
    blocked = blocked or set()
    if start not in graph.nodes or start in blocked:
        return frozenset()
    reached = {start}
    pending = [start]
    while pending:
        current = pending.pop()
        for neighbor, _ in graph.neighbors(current):
            if neighbor not in blocked and neighbor not in reached:
                reached.add(neighbor)
                pending.append(neighbor)
    return frozenset(reached)


def _safe_semantic_goal(
    graph,
    seed: tuple[float, float],
    *,
    blocked: set[tuple[int, int]] | None = None,
    reachable: frozenset[tuple[int, int]] | None = None,
):
    blocked = blocked or set()
    sx, sy = seed

    candidates = []
    for key, node in graph.nodes.items():
        if key in blocked or (reachable is not None and key not in reachable):
            continue

        distance = math.hypot(node.x - sx, node.y - sy)
        if distance > SEMANTIC_SNAP_RADIUS:
            continue

        degree = _degree(node)
        wall_penalty = max(0, 4 - degree) * 0.20
        candidates.append(
            (distance + wall_penalty, distance, -degree, key, node)
        )

    if not candidates:
        return None

    candidates.sort(key=lambda item: (item[0], item[1], item[2]))
    _, offset, neg_degree, key, node = candidates[0]
    return key, (node.x, node.y), offset, -neg_degree


def _frontier_goal(
    graph,
    seed: tuple[float, float],
    current: tuple[float, float],
    *,
    blocked: set[tuple[int, int]] | None = None,
    reachable: frozenset[tuple[int, int]] | None = None,
):
    """Pick a reachable cell that safely advances toward an unresolved seed."""
    blocked = blocked or set()
    sx, sy = seed
    cx, cy = current
    current_remaining = math.hypot(sx - cx, sy - cy)

    ranked = []
    for key, node in graph.nodes.items():
        if key in blocked or (reachable is not None and key not in reachable):
            continue

        degree = _degree(node)
        if degree < FRONTIER_MIN_DEGREE:
            continue

        remaining = math.hypot(node.x - sx, node.y - sy)
        progress = current_remaining - remaining
        travel = math.hypot(node.x - cx, node.y - cy)

        if progress < SEMANTIC_PROGRESS_EPSILON:
            continue
        if travel < 0.70:
            continue

        score = (
            remaining
            + max(0, 4 - degree) * 0.25
            + travel * 0.025
        )
        ranked.append(
            (score, remaining, -progress, -degree, key, node, travel)
        )

    if not ranked:
        return None

    ranked.sort(key=lambda item: (item[0], item[1], item[2], item[3]))
    _, remaining, neg_progress, neg_degree, key, node, travel = ranked[0]

    return {
        "key": key,
        "point": (node.x, node.y),
        "remaining": remaining,
        "progress": -neg_progress,
        "degree": -neg_degree,
        "travel": travel,
    }


def _scan_edge_ratio(graph, current, radius_x: float, radius_y: float) -> float:
    """How close the live player is to the boundary of this graph's scan."""
    cx, cy = current
    ox, oy = graph.origin

    rx = max(float(radius_x), 1e-6)
    ry = max(float(radius_y), 1e-6)

    return max(
        abs(cx - ox) / rx,
        abs(cy - oy) / ry,
    )


def install() -> None:
    """Keep layout compatibility; never install the retired collider follower.

    The graph selectors above are retained as historical algorithm fixtures,
    not as an executable source of live topology or a movement fallback.
    """
    global _INSTALLED
    if not _INSTALLED:
        skeld_route_layout_v5.apply()
        _INSTALLED = True
