"""Keep the Electrical turn inside the east aisle and connect the upper floor.

These are static route hints from solo movement. The data floor is a route
endpoint only. Task identity, eligibility and reach still require live checks.
"""
from __future__ import annotations

import skeld_route_layout_v13 as previous

ROOM_ANCHORS = dict(previous.ROOM_ANCHORS)
WAYPOINTS = dict(previous.WAYPOINTS, electrical_east_floor=(-6.8, -11.0),
                 electrical_upper_floor=(-6.8, -8.8),
                 electrical_floor=ROOM_ANCHORS['electrical'],
                 electrical_data_floor=(-9.74, -7.84))
ROOM_GATEWAYS = dict(previous.ROOM_GATEWAYS)
EDGES = previous.EDGES + (
    ('electrical_upper_floor', 'electrical_floor'),
    ('electrical_floor', 'electrical_data_floor'),
)
LEGACY_WAYPOINT_ALIASES = dict(previous.LEGACY_WAYPOINT_ALIASES)
CONSOLE_APPROACHES = dict(previous.CONSOLE_APPROACHES)
