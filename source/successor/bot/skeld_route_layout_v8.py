"""Static east-corridor turns; map-wide clearance remains unqualified.

V314's production Shields approach stopped against the inside corner while
trying the direct O2-to-lower-east edge. V315 passed that corner but stopped
at the next bend. V316 reached the unchanged Shields anchor using both turns.
Its later Communications approach failed; other routes remain unqualified.
No room destination or runtime geometry query changes.
"""
from __future__ import annotations

import skeld_route_layout_v7 as previous

ROOM_ANCHORS = dict(previous.ROOM_ANCHORS)
WAYPOINTS = dict(previous.WAYPOINTS, east_mid_turn=(12., -3.4),
                 east_lower_turn=(9.5, -6.1))
ROOM_GATEWAYS = dict(previous.ROOM_GATEWAYS)
EDGES = tuple(edge for edge in previous.EDGES
              if frozenset(edge) not in (frozenset(('o2_door', 'east_lower_hall')),
                                        frozenset(('east_lower_hall', 'shields_north_hall')))) + (
    ('o2_door', 'east_mid_turn'),
    ('east_mid_turn', 'east_lower_hall'),
    ('east_lower_hall', 'east_lower_turn'),
    ('east_lower_turn', 'shields_north_hall'),
)
LEGACY_WAYPOINT_ALIASES = dict(previous.LEGACY_WAYPOINT_ALIASES)
