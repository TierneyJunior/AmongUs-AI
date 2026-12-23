"""Public floor hints for Communications, Storage and Electrical.

V317-V321 exposed the desk, cargo, doorway and cabinet obstructions.
V322 reached all four unchanged room anchors in one supervised route suite.
These authored hints add no runtime geometry or actor query. Other routes,
reverse travel, console approach and task completion remain unqualified.
"""
from __future__ import annotations

import skeld_route_layout_v8 as previous

ROOM_ANCHORS = dict(previous.ROOM_ANCHORS)
WAYPOINTS = dict(previous.WAYPOINTS, comms_door=(5.2, -14.4),
                 storage_center=(-.3, -15.5), storage_east_hall=(.8, -12.2),
                 storage_east_bottom=(.8, -15.5), storage_west_door=(-5.5, -14.4),
                 electrical_south_hall=(-9.1, -14.4), electrical_door=(-9.1, -12.6),
                 electrical_entry_floor=(-9.1, -11.0), electrical_east_floor=(-6.5, -11.0),
                 electrical_upper_floor=(-6.5, -8.8))
ROOM_GATEWAYS = dict(previous.ROOM_GATEWAYS, electrical='electrical_upper_floor')
EDGES = tuple(edge for edge in previous.EDGES
              if frozenset(edge) not in (frozenset(('storage_center', 'comms_north_hall')),
                                        frozenset(('storage_center', 'storage_north_hall')),
                                        frozenset(('electrical_door', 'storage_north_hall')))) + (
    ('comms_north_hall', 'storage_east_hall'),
    ('storage_north_hall', 'storage_east_hall'),
    ('storage_east_hall', 'storage_east_bottom'),
    ('storage_east_bottom', 'storage_center'),
    ('storage_center', 'storage_west_door'),
    ('storage_west_door', 'electrical_south_hall'),
    ('electrical_south_hall', 'electrical_door'),
    ('electrical_door', 'electrical_entry_floor'),
    ('electrical_entry_floor', 'electrical_east_floor'),
    ('electrical_east_floor', 'electrical_upper_floor'),
)
LEGACY_WAYPOINT_ALIASES = dict(previous.LEGACY_WAYPOINT_ALIASES)
