"""Guide the Weapons data route through the aisle west of the turret.

The straight return from the north console stalled above the turret in
solo play. These static points grant no task or clearance evidence.
"""
from __future__ import annotations

import skeld_route_layout_v14 as previous

ROOM_ANCHORS = dict(previous.ROOM_ANCHORS)
ROOM_GATEWAYS = dict(previous.ROOM_GATEWAYS)
WAYPOINTS = dict(previous.WAYPOINTS, weapons_west_aisle=(8.27, 1.8),
                 weapons_north_turn=(8.27, 2.85), weapons_data_floor=(8.75, 3.35))
EDGES = previous.EDGES + (
    ('weapons_south_door', 'weapons_west_aisle'),
    ('weapons_west_aisle', 'weapons_north_turn'),
    ('weapons_north_turn', 'weapons_data_floor'),
)
LEGACY_WAYPOINT_ALIASES = dict(previous.LEGACY_WAYPOINT_ALIASES)
CONSOLE_APPROACHES = dict(previous.CONSOLE_APPROACHES)
