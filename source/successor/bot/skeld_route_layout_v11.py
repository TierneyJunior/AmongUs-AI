"""Connect the MedBay doorway to the room anchor and sample floor.

The floor endpoint comes from a supervised solo console approach. It is
only a route waypoint. Target selection and interaction still require the
current player's task and a live console observation.
"""
from __future__ import annotations

import skeld_route_layout_v10 as previous

ROOM_ANCHORS = dict(previous.ROOM_ANCHORS)
WAYPOINTS = dict(previous.WAYPOINTS, medbay_floor=ROOM_ANCHORS['medbay'],
                 medbay_sample_floor=(-6.81, -4.26))
ROOM_GATEWAYS = dict(previous.ROOM_GATEWAYS)
EDGES = previous.EDGES + (
    ('medbay_door', 'medbay_floor'),
    ('medbay_floor', 'medbay_sample_floor'),
)
LEGACY_WAYPOINT_ALIASES = dict(previous.LEGACY_WAYPOINT_ALIASES)
CONSOLE_APPROACHES = dict(previous.CONSOLE_APPROACHES)
