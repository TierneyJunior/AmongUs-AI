"""Line up with the Navigation doorway before crossing the east hallway."""
from __future__ import annotations

import skeld_route_layout_v16 as previous

ROOM_ANCHORS = dict(previous.ROOM_ANCHORS)
ROOM_GATEWAYS = dict(previous.ROOM_GATEWAYS)
WAYPOINTS = dict(previous.WAYPOINTS, navigation_junction=(11.94, -4.36),
                 navigation_west_hall=(13.5, -4.36), navigation_door=(16.7, -4.36))
EDGES = tuple(edge for edge in previous.EDGES if edge not in (
    ('east_mid_turn', 'east_lower_hall'), ('east_lower_hall', 'navigation_west_hall')
)) + (('east_mid_turn', 'navigation_junction'), ('navigation_junction', 'east_lower_hall'),
      ('navigation_junction', 'navigation_west_hall'))
LEGACY_WAYPOINT_ALIASES = dict(previous.LEGACY_WAYPOINT_ALIASES)
CONSOLE_APPROACHES = dict(previous.CONSOLE_APPROACHES)
