"""Follow the bend in the west Weapons railing before the north console."""
from __future__ import annotations

import skeld_route_layout_v15 as previous

ROOM_ANCHORS = dict(previous.ROOM_ANCHORS)
ROOM_GATEWAYS = dict(previous.ROOM_GATEWAYS)
WAYPOINTS = dict(previous.WAYPOINTS, weapons_west_aisle=(8.31, 2.35),
                 weapons_north_turn=(8.61, 2.77))
EDGES = previous.EDGES
LEGACY_WAYPOINT_ALIASES = dict(previous.LEGACY_WAYPOINT_ALIASES)
CONSOLE_APPROACHES = dict(previous.CONSOLE_APPROACHES)
