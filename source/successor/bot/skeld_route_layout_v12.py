"""Keep westbound movement in the hall until inside Upper Engine.

Solo patrol reached Reactor along this route. Reverse clearance and task
approaches still need live trials.
"""
from __future__ import annotations

import skeld_route_layout_v11 as previous

ROOM_ANCHORS = dict(previous.ROOM_ANCHORS)
WAYPOINTS = dict(previous.WAYPOINTS, west_top_hall=(-9.2, 1.25),
                 upper_engine_entry=(-15.45, 1.25), upper_engine_door=(-15.45, -.9),
                 upper_engine_floor=ROOM_ANCHORS['upper_engine'])
ROOM_GATEWAYS = dict(previous.ROOM_GATEWAYS)
EDGES = tuple(edge for edge in previous.EDGES
              if edge not in (('west_top_hall', 'upper_engine_door'),
                              ('upper_engine_door', 'west_mid_hall'))) + (
    ('west_top_hall', 'upper_engine_entry'),
    ('upper_engine_entry', 'upper_engine_door'),
    ('upper_engine_door', 'upper_engine_floor'),
    ('upper_engine_floor', 'west_mid_hall'),
)
LEGACY_WAYPOINT_ALIASES = dict(previous.LEGACY_WAYPOINT_ALIASES)
CONSOLE_APPROACHES = dict(previous.CONSOLE_APPROACHES)
