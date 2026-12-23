"""Use the north-south corridor for Admin and enter Communications via Storage.

One solo run reached Communications from Cafeteria. The reverse direction,
Admin turn and console approaches still need live tests.
"""
from __future__ import annotations

import skeld_route_layout_v12 as previous

ROOM_ANCHORS = dict(previous.ROOM_ANCHORS)
ROOM_GATEWAYS = dict(previous.ROOM_GATEWAYS)
WAYPOINTS = dict(previous.WAYPOINTS, cafe_inner_gap=(1.3, 2.5), admin_junction=(-.8, -7.1))
del WAYPOINTS['admin_east_hall']
LEGACY_WAYPOINT_ALIASES = {k: v for k, v in previous.LEGACY_WAYPOINT_ALIASES.items()
                           if v != 'admin_east_hall'}
CONSOLE_APPROACHES = dict(previous.CONSOLE_APPROACHES)
EDGES = tuple(edge for edge in previous.EDGES
              if 'admin_east_hall' not in edge and edge not in (
                  ('cafeteria_south_door', 'admin_door'),
                  ('admin_door', 'storage_north_hall'),
                  ('cafeteria_south_door', 'storage_north_hall'))) + (
    ('cafeteria_spawn_north_floor', 'cafe_inner_gap'),
    ('cafe_inner_gap', 'cafeteria_southeast_floor'),
    ('cafeteria_south_door', 'admin_junction'),
    ('admin_junction', 'admin_door'),
    ('admin_junction', 'storage_north_hall'),
)
