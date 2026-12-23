"""Candidate public floor routes around the Shields railing and Cafe table.

The room anchors and v9 routes are retained. Console approach and clearance
remain unverified until a supervised native test; no geometry query is added.
"""
from __future__ import annotations

import skeld_route_layout_v9 as previous

ROOM_ANCHORS = dict(previous.ROOM_ANCHORS)
WAYPOINTS = dict(previous.WAYPOINTS, shields_south_floor=(9.3, -14.15),
                 shields_console_floor=(7.8, -14.15),
                 cafeteria_northeast_floor=(1.7, 5.3), cafeteria_east_floor=(4.6, 3.1))
ROOM_GATEWAYS = dict(previous.ROOM_GATEWAYS)
EDGES = tuple(edge for edge in previous.EDGES
              if frozenset(edge) != frozenset(('cafeteria_center', 'cafeteria_east_door'))) + (
    ('cafeteria_center', 'cafeteria_northeast_floor'),
    ('cafeteria_northeast_floor', 'cafeteria_east_floor'),
    ('cafeteria_east_floor', 'cafeteria_east_door'),
    ('shields_door', 'shields_south_floor'),
    ('shields_south_floor', 'shields_console_floor'),
)
LEGACY_WAYPOINT_ALIASES = dict(previous.LEGACY_WAYPOINT_ALIASES)
CONSOLE_APPROACHES = {'PrimeShields': 'shields_console_floor'}
