"""Immutable map data shared by navigation, task selection and world inference.

Only Skeld is registered for gameplay. Tests may inject an explicit synthetic
profile; creating a profile never registers or enables a real map.
"""
from __future__ import annotations

from dataclasses import dataclass, field
import heapq
import math
from types import MappingProxyType
from typing import Mapping

Point = tuple[float, float]


@dataclass(frozen=True)
class MapProfile:
    key: str
    revision: int
    map_id: int
    map_type: str
    anchors: Mapping[str, Point]
    waypoints: Mapping[str, Point]
    edges: tuple[tuple[str, str], ...]
    gateways: Mapping[str, str]
    aliases: Mapping[str, str]
    upload_room: str
    hierarchy_tokens: Mapping[str, str]
    stage_distance_overrides: Mapping[str, float]
    wiring_panels: Mapping[str, Point] = field(default_factory=dict)
    room_aliases: Mapping[str, str] = field(default_factory=dict)
    console_approaches: Mapping[str, str] = field(default_factory=dict)

    def __post_init__(self):
        if (not isinstance(self.key, str) or not self.key or type(self.revision) is not int or self.revision < 1
                or type(self.map_id) is not int or not isinstance(self.map_type, str) or not self.map_type):
            raise ValueError('invalid map profile identity')
        for name in ('anchors', 'waypoints', 'wiring_panels'):
            points = {key: tuple(value) for key, value in getattr(self, name).items()}
            if (not points and name != 'wiring_panels') or any(len(p) != 2 or not all(type(v) in (int, float) and math.isfinite(v) for v in p) for p in points.values()):
                raise ValueError('invalid map profile coordinates')
            object.__setattr__(self, name, MappingProxyType(points))
        for name in ('gateways', 'aliases', 'hierarchy_tokens', 'stage_distance_overrides', 'room_aliases', 'console_approaches'):
            object.__setattr__(self, name, MappingProxyType(dict(getattr(self, name))))
        if (any(not isinstance(key, str) for name in ('anchors', 'waypoints', 'wiring_panels', 'gateways', 'aliases', 'hierarchy_tokens', 'stage_distance_overrides', 'room_aliases', 'console_approaches') for key in getattr(self, name))
                or any(not isinstance(value, str) for name in ('gateways', 'aliases', 'hierarchy_tokens', 'room_aliases', 'console_approaches') for value in getattr(self, name).values())
                or any(type(value) not in (int, float) or not math.isfinite(value) or value <= 0 for value in self.stage_distance_overrides.values())
                or any(room not in self.anchors for room in self.wiring_panels)
                or any(room not in self.anchors for room in self.room_aliases.values())):
            raise ValueError('invalid map profile semantics')
        object.__setattr__(self, 'edges', tuple(tuple(edge) for edge in self.edges))
        if (set(self.gateways) != set(self.anchors) or self.upload_room not in self.anchors
                or any(value not in self.waypoints for value in self.gateways.values())
                or any(value not in self.waypoints for value in self.aliases.values())
                or any(value not in self.waypoints for value in self.console_approaches.values())
                or any(len(edge) != 2 or any(node not in self.waypoints for node in edge) for edge in self.edges)):
            raise ValueError('invalid map profile topology or task destination')
        reached = {next(iter(self.waypoints))}
        while True:
            expanded = reached | {b for a, b in self.edges if a in reached} | {a for a, b in self.edges if b in reached}
            if expanded == reached:
                break
            reached = expanded
        if reached != set(self.waypoints):
            raise ValueError('disconnected map profile')

    @property
    def identity(self) -> dict:
        return {'key': self.key, 'revision': self.revision, 'mapId': self.map_id, 'mapType': self.map_type}

    def matches(self, state: object) -> bool:
        game = state.get('game') if isinstance(state, dict) else None
        current = game.get('map') if isinstance(game, dict) else None
        return (isinstance(current, dict) and type(current.get('id')) is int
                and current['id'] == self.map_id and current.get('type') == self.map_type)

    def require(self, state: object) -> None:
        if not self.matches(state):
            raise RuntimeError('Unsupported or mismatched map identity; no map action is permitted.')

    def nearest_waypoint(self, x: float, y: float) -> tuple[str, float]:
        key = min(self.waypoints, key=lambda name: math.dist((x, y), self.waypoints[name]))
        return key, math.dist((x, y), self.waypoints[key])

    def console_approach(self, task_type: str, target: Point, max_distance: float) -> Point | None:
        name = self.console_approaches.get(task_type)
        if name is None:
            return None
        point = self.waypoints[name]
        if (len(target) != 2 or any(type(v) not in (int, float) or not math.isfinite(v) for v in target)
                or type(max_distance) not in (int, float) or not math.isfinite(max_distance) or max_distance <= 0
                or math.dist(point, target) > max_distance):
            raise RuntimeError('public console approach differs from observed target')
        return point

    def path(self, start: str, goal: str) -> list[str]:
        if start not in self.waypoints or goal not in self.waypoints:
            raise ValueError('unknown profile waypoint')
        adjacency = {key: [] for key in self.waypoints}
        for a, b in self.edges:
            cost = math.dist(self.waypoints[a], self.waypoints[b])
            adjacency[a].append((b, cost)); adjacency[b].append((a, cost))
        todo, costs, previous = [(0.0, start)], {start: 0.0}, {}
        while todo:
            cost, node = heapq.heappop(todo)
            if cost != costs[node]:
                continue
            if node == goal:
                route = [goal]
                while route[-1] != start:
                    route.append(previous[route[-1]])
                return route[::-1]
            for neighbor, weight in adjacency[node]:
                candidate = cost + weight
                if candidate < costs.get(neighbor, float('inf')):
                    costs[neighbor], previous[neighbor] = candidate, node
                    heapq.heappush(todo, (candidate, neighbor))
        raise RuntimeError('unreachable profile waypoint')

    def nearest_room(self, x: float, y: float) -> tuple[str, float]:
        key = min(self.anchors, key=lambda name: math.dist((x, y), self.anchors[name]))
        return key, math.dist((x, y), self.anchors[key])

    def task_destination(self, task: dict) -> str | None:
        room = str(task.get('room') or '').strip().lower()
        if str(task.get('taskType') or '').lower() == 'uploaddata' and int(task.get('step') or 0) > 0:
            room = self.upload_room
        return room if room in self.anchors else None


# Candidate v17 turns at the Navigation hallway junction.
import skeld_route_layout_v17 as _skeld
SKELD = MapProfile(
    'skeld', 17, 0, 'Skeld', _skeld.ROOM_ANCHORS, _skeld.WAYPOINTS,
    _skeld.EDGES, _skeld.ROOM_GATEWAYS, _skeld.LEGACY_WAYPOINT_ALIASES,
    'admin', {'admin': '/admin/', 'cafeteria': '/cafeteria/', 'communications': '/comms/',
              'electrical': '/electrical/', 'navigation': '/cockpit/', 'weapons': '/weapons/'},
    {'cafeteria': 11.0},
    {'cafeteria': (-5.2812, 5.2464), 'admin': (1.3932, -6.4098),
     'storage': (-1.9308, -8.7180), 'electrical': (-7.7310, -7.6668),
     'security': (-15.5592, -4.5882), 'navigation': (14.5236, -3.7686)},
    {'cafe': 'cafeteria', 'cafeteria': 'cafeteria', 'admin': 'admin', 'storage': 'storage',
     'electrical': 'electrical', 'security': 'security', 'nav': 'navigation', 'navigation': 'navigation'},
    console_approaches=_skeld.CONSOLE_APPROACHES,
)
PRODUCTION_PROFILES = (SKELD,)


def profile_for_state(state: object) -> MapProfile | None:
    return next((profile for profile in PRODUCTION_PROFILES if profile.matches(state)), None)


def require_profile(state: object, profile: MapProfile | None = None) -> MapProfile:
    selected = profile if profile is not None else profile_for_state(state)
    if selected is None:
        raise RuntimeError('Unsupported or missing map identity; no map action is permitted.')
    selected.require(state)
    return selected
