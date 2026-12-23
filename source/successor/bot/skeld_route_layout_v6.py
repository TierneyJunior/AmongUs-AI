"""Static Weapons entry below the visible cannon; map-wide clearance unknown.

V306 entered Weapons but stopped before the v5 interior point (10.1, 3.0).
The lower entry was reached in V308; its southward detour hit the lower rail.
V310 reached the unchanged room anchor from Cafeteria using this entry and the
existing gateway. That single native route does not qualify other directions,
doors or spawns. This hint uses no runtime collider, actor or door information.
"""
from __future__ import annotations

import skeld_route_layout_v5 as previous

ROOM_ANCHORS = dict(previous.ROOM_ANCHORS)
WAYPOINTS = dict(previous.WAYPOINTS, weapons_center=(7.4, 1.2))
ROOM_GATEWAYS = dict(previous.ROOM_GATEWAYS)
EDGES = tuple(previous.EDGES)
LEGACY_WAYPOINT_ALIASES = dict(previous.LEGACY_WAYPOINT_ALIASES)
