"""Static south Cafeteria detour; map-wide clearance remains unqualified.

V311's production task approach stopped near the emergency table. The v6
center-to-south edge crosses that visible table. V312's first detour hit the
lower-right table. V313 reached the unchanged south-exit waypoint through the
gap using this route from one spawn. Other directions/spawns remain unproven.
No runtime geometry is read and no semantic room destination is moved.
"""
from __future__ import annotations

import skeld_route_layout_v6 as previous

ROOM_ANCHORS = dict(previous.ROOM_ANCHORS)
WAYPOINTS = dict(previous.WAYPOINTS, cafeteria_southeast_floor=(1.3, .5),
                 cafeteria_south_floor=(0., -.5), cafeteria_spawn_north_floor=(-.3, 2.5))
ROOM_GATEWAYS = dict(previous.ROOM_GATEWAYS)
EDGES = tuple(edge for edge in previous.EDGES
              if edge != ('cafeteria_center', 'cafeteria_south_door')) + (
    ('cafeteria_east_door', 'cafeteria_southeast_floor'),
    ('cafeteria_southeast_floor', 'cafeteria_south_floor'),
    ('cafeteria_south_floor', 'cafeteria_south_door'),
    ('cafeteria_center', 'cafeteria_spawn_north_floor'),
)
LEGACY_WAYPOINT_ALIASES = dict(previous.LEGACY_WAYPOINT_ALIASES)
