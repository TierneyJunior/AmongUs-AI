from __future__ import annotations

"""Skeld semantic route layout v5.

v5 removes room-interior/transit seeds that were not supported by live scans.
Static points are only topology hints. The current navigator follows public
profile routes using fresh own-motion feedback; it never scans unseen colliders
or treats these historical seed choices as verified clearance.

Exact task-console positions are never hard-coded here; they continue to come
from bridge task-target telemetry.
"""

import math


ROOM_ANCHORS: dict[str, tuple[float, float]] = {
    "cafeteria": (-1.0, 3.0),
    "weapons": (9.3, 1.0),
    "o2": (6.5, -3.8),
    "navigation": (16.5, -4.8),
    "shields": (9.3, -12.3),
    "communications": (4.0, -15.5),
    "storage": (-1.5, -15.5),
    "admin": (4.5, -7.9),
    "electrical": (-7.5, -8.8),
    "lower_engine": (-17.0, -13.5),
    "upper_engine": (-17.0, -1.3),
    "security": (-13.5, -5.5),
    "reactor": (-20.5, -5.5),
    "medbay": (-9.0, -4.0),
}


# Corridor/door/junction seeds only. They are not exact movement targets.
WAYPOINTS: dict[str, tuple[float, float]] = {
    # Cafeteria.
    "cafeteria_center": (0.0, 5.3),
    "cafeteria_west_door": (-5.0, 1.2),
    "cafeteria_south_door": (-0.9, -3.1),
    "cafeteria_east_door": (4.6, 1.2),

    # Upper-west corridor.
    "west_top_hall": (-9.2, 0.8),
    "medbay_door": (-8.8, -2.2),
    "upper_engine_door": (-15.0, -0.9),

    # Reactor / Security / engine spine.
    "west_mid_hall": (-17.0, -5.5),
    "reactor_door": (-19.8, -5.5),
    "security_door": (-14.5, -5.5),
    "west_lower_hall": (-16.5, -9.5),
    "lower_engine_east": (-12.1, -11.4),

    # Electrical / Storage. These are based on corridor points that previously
    # produced successful room routes in the project.
    "electrical_door": (-7.5, -8.4),
    "storage_north_hall": (-0.3, -9.8),
    "storage_center": (-1.0, -13.5),
    "storage_south_hall": (-0.3, -16.0),

    # Admin / south-east loop.
    "admin_door": (2.6, -7.1),
    "admin_east_hall": (6.3, -9.5),
    "comms_north_hall": (5.2, -12.2),
    "comms_door": (4.0, -14.4),

    # Shields / east lower corridor.
    "shields_west_hall": (7.7, -12.5),
    "shields_door": (9.3, -12.3),
    "shields_north_hall": (9.3, -10.3),
    "east_lower_hall": (11.8, -6.5),

    # O2 / Navigation.
    "o2_door": (9.6, -3.4),
    "navigation_west_hall": (13.5, -4.8),
    "navigation_door": (16.7, -4.8),

    # Weapons / east Cafeteria.
    "weapons_south_door": (8.45, 1.1),
    "weapons_center": (10.1, 3.0),
}


ROOM_GATEWAYS: dict[str, str] = {
    "cafeteria": "cafeteria_center",
    "weapons": "weapons_south_door",
    "o2": "o2_door",
    "navigation": "navigation_door",
    "shields": "shields_door",
    "communications": "comms_door",
    "storage": "storage_center",
    "admin": "admin_door",
    "electrical": "electrical_door",
    "lower_engine": "lower_engine_east",
    "upper_engine": "upper_engine_door",
    "security": "security_door",
    "reactor": "reactor_door",
    "medbay": "medbay_door",
}


# Undirected semantic topology. No room interior is needed to cross the ship.
EDGES: tuple[tuple[str, str], ...] = (
    # Cafeteria exits.
    ("cafeteria_center", "cafeteria_west_door"),
    ("cafeteria_center", "cafeteria_south_door"),
    ("cafeteria_center", "cafeteria_east_door"),

    # West/top.
    ("cafeteria_west_door", "west_top_hall"),
    ("west_top_hall", "medbay_door"),
    ("west_top_hall", "upper_engine_door"),

    # Reactor/Security/engine spine.
    ("upper_engine_door", "west_mid_hall"),
    ("west_mid_hall", "reactor_door"),
    ("west_mid_hall", "security_door"),
    ("west_mid_hall", "west_lower_hall"),
    ("west_lower_hall", "lower_engine_east"),

    # Proven Lower Engine / Electrical / Storage connection.
    ("lower_engine_east", "electrical_door"),
    ("electrical_door", "storage_north_hall"),

    # Cafeteria south / Admin / Storage.
    ("cafeteria_south_door", "admin_door"),
    ("cafeteria_south_door", "storage_north_hall"),
    ("admin_door", "storage_north_hall"),
    ("admin_door", "admin_east_hall"),
    ("storage_north_hall", "storage_center"),
    ("storage_center", "storage_south_hall"),

    # Storage/Admin to Comms without using Communications itself as transit.
    ("storage_center", "comms_north_hall"),
    ("admin_east_hall", "comms_north_hall"),
    ("comms_north_hall", "comms_door"),

    # East branch.
    ("cafeteria_east_door", "weapons_center"),
    ("weapons_center", "weapons_south_door"),
    ("weapons_south_door", "o2_door"),
    ("o2_door", "east_lower_hall"),
    ("east_lower_hall", "navigation_west_hall"),
    ("navigation_west_hall", "navigation_door"),
    ("east_lower_hall", "shields_north_hall"),
    ("shields_north_hall", "shields_door"),
    ("shields_door", "shields_west_hall"),
    ("shields_west_hall", "comms_north_hall"),
)


LEGACY_WAYPOINT_ALIASES: dict[str, str] = {
    "cafeteria_left": "cafeteria_west_door",
    "cafeteria_south": "cafeteria_south_door",
    "cafeteria_right": "cafeteria_east_door",
    "weapons": "weapons_center",
    "weapons_south": "weapons_south_door",
    "o2": "o2_door",
    "o2_lower": "east_lower_hall",
    "navigation": "navigation_door",
    "shields_upper": "shields_north_hall",
    "shields": "shields_door",
    "comms_upper": "comms_north_hall",
    "communications": "comms_door",
    "storage_north": "storage_north_hall",
    "storage_south": "storage_south_hall",
    # Old storage_west is intentionally mapped onto the proven north corridor.
    "storage_west": "storage_north_hall",
    "electrical_entry": "electrical_door",
    "lower_engine_right": "lower_engine_east",
    "lower_engine": "lower_engine_east",
    "lower_engine_upper": "west_lower_hall",
    "upper_engine_lower": "upper_engine_door",
    "upper_engine": "upper_engine_door",
    "security": "security_door",
    "reactor": "reactor_door",
    "medbay": "medbay_door",
    "medbay_upper": "west_top_hall",
    "admin": "admin_door",
    "admin_right": "admin_east_hall",
}


def _distance(a: tuple[float, float], b: tuple[float, float]) -> float:
    return math.hypot(a[0] - b[0], a[1] - b[1])


def validate() -> None:
    for room, gateway in ROOM_GATEWAYS.items():
        if room not in ROOM_ANCHORS or gateway not in WAYPOINTS:
            raise RuntimeError(f"invalid v5 room gateway: {room!r} -> {gateway!r}")

    for a, b in EDGES:
        if a not in WAYPOINTS or b not in WAYPOINTS:
            raise RuntimeError(f"invalid v5 edge: {(a, b)!r}")
        distance = _distance(WAYPOINTS[a], WAYPOINTS[b])
        if distance > 9.0:
            raise RuntimeError(
                f"v5 edge is too long for local scan: {(a, b)!r} ({distance:.2f})"
            )

    adjacency = {name: set() for name in WAYPOINTS}
    for a, b in EDGES:
        adjacency[a].add(b)
        adjacency[b].add(a)

    start = next(iter(WAYPOINTS))
    seen = {start}
    todo = [start]
    while todo:
        node = todo.pop()
        for neighbor in adjacency[node]:
            if neighbor not in seen:
                seen.add(neighbor)
                todo.append(neighbor)

    if len(seen) != len(WAYPOINTS):
        raise RuntimeError(
            f"v5 topology disconnected: {sorted(set(WAYPOINTS) - seen)}"
        )


def apply() -> None:
    import skeld_navigation as nav

    validate()

    nav.ROOM_ANCHORS.clear()
    nav.ROOM_ANCHORS.update(ROOM_ANCHORS)

    nav.WAYPOINTS.clear()
    nav.WAYPOINTS.update(WAYPOINTS)

    nav.ROOM_GATEWAYS.clear()
    nav.ROOM_GATEWAYS.update(ROOM_GATEWAYS)

    if nav.ROOM_TARGETS is not nav.ROOM_GATEWAYS:
        nav.ROOM_TARGETS.clear()
        nav.ROOM_TARGETS.update(ROOM_GATEWAYS)

    nav.EDGES = EDGES
    nav.SKELETON = nav._build_skeleton()

    setattr(nav, "LEGACY_WAYPOINT_ALIASES", dict(LEGACY_WAYPOINT_ALIASES))
    setattr(nav, "ROUTE_LAYOUT_VERSION", 5)
