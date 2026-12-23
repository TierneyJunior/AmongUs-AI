from __future__ import annotations

import fair_view

import heapq
import json
import math
import socket
import time
import uuid
from pathlib import Path

from navigation import NavGraph
from bridge_compatibility import (SOURCE_BRIDGE_VERSION, navigation_cache_identity,
                                  static_navigation_cache_identity, require_bridge, require_telemetry)

BRIDGE_VERSION = SOURCE_BRIDGE_VERSION
TELEMETRY_VERSION = 1
CACHE_FORMAT = 3
CACHE_PATH = Path(__file__).with_name("cache") / "skeld_local_nav.json"
_CACHE_WRITE_WARNING_SHOWN = False

SCAN_RADIUS_X = 11.0
SCAN_RADIUS_Y = 11.0
SCAN_CELL_SIZE = 0.45
CACHE_NEAREST_NODE_LIMIT = 0.80
TARGET_NEAREST_NODE_LIMIT = 1.10

WAYPOINT_TOLERANCE = 0.20
SOFT_WAYPOINT_TOLERANCE = 0.31
CONTROL_TICK = 0.055
WAYPOINT_TIMEOUT = 2.4
STUCK_TIMEOUT = 1.0
ROOM_ARRIVAL_RADIUS = 0.90
FOLLOW_DISTANCE = 1.25

# EHR-native safe room positions from its RandomSpawn.SkeldSpawnMap. These are
# the semantic destinations shown to Qwen and used for final room arrival.
ROOM_ANCHORS: dict[str, tuple[float, float]] = {
    "cafeteria": (-1.0, 3.0),
    "weapons": (9.3, 1.0),
    "o2": (6.5, -3.8),
    "navigation": (16.5, -4.8),
    "shields": (9.3, -12.3),
    "communications": (4.0, -15.5),
    "storage": (-1.5, -15.5),
    "admin": (4.5, -7.9),
    "electrical": (-7.5, -8.8),
    "lower_engine": (-17.0, -13.5),
    "upper_engine": (-17.0, -1.3),
    "security": (-13.5, -5.5),
    "reactor": (-20.5, -5.5),
    "medbay": (-9.0, -4.0),
}

# Historical corridor/room hints retained for topology-format compatibility.
# Active instances use the immutable MapProfile snapshot. Neither these points
# nor static profile edges are live collision or clearance evidence.
WAYPOINTS: dict[str, tuple[float, float]] = {
    "cafeteria_center": (0.0, 5.3),
    "cafeteria_left": (-5.2, 1.2),
    "cafeteria_south": (-0.9, -3.1),
    "cafeteria_right": (4.6, 1.2),
    "weapons": (10.1, 3.0),
    "weapons_south": (8.45, 1.1),
    "o2": (9.6, -3.4),
    "o2_lower": (11.8, -6.5),
    "navigation": (16.7, -4.8),
    "shields_upper": (9.3, -10.3),
    "shields": (9.5, -14.1),
    "comms_upper": (5.2, -12.2),
    "communications": (3.8, -15.4),
    "storage_north": (-0.3, -9.8),
    "storage_south": (-0.28, -16.4),
    "storage_west": (-4.5, -14.3),
    "electrical_entry": (-7.5, -8.4),
    "lower_engine_right": (-12.1, -11.4),
    "lower_engine": (-15.4, -13.1),
    "lower_engine_upper": (-16.8, -9.8),
    "upper_engine_lower": (-16.8, -1.0),
    "upper_engine": (-15.2, 2.4),
    "security": (-13.8, -4.5),
    "reactor": (-20.9, -5.4),
    "medbay": (-7.3, -4.6),
    "medbay_upper": (-9.2, -2.1),
    "admin": (2.6, -7.1),
    "admin_right": (6.3, -9.5),
}

# Each semantic room first routes to a nearby topology gateway, then performs a
# final local A* leg to the EHR-native ROOM_ANCHOR above.
ROOM_GATEWAYS: dict[str, str] = {
    "cafeteria": "cafeteria_center",
    "weapons": "weapons_south",
    "o2": "o2",
    "navigation": "navigation",
    "shields": "shields",
    "communications": "communications",
    "storage": "storage_south",
    "admin": "admin",
    "electrical": "electrical_entry",
    "lower_engine": "lower_engine",
    "upper_engine": "upper_engine",
    "security": "security",
    "reactor": "reactor",
    "medbay": "medbay",
}

# Backward-compatible exported room-name collection used by skeld_ai.py.
ROOM_TARGETS = ROOM_GATEWAYS

# Conservative undirected topology skeleton. Shortcuts that might cross room
# walls were intentionally omitted; live A* still validates every leg.
EDGES: tuple[tuple[str, str], ...] = (
    # Cafeteria and west/east/south exits.
    ("cafeteria_center", "cafeteria_left"),
    ("cafeteria_center", "cafeteria_south"),
    ("cafeteria_center", "cafeteria_right"),
    # West branch: Cafeteria -> MedBay/Upper Engine -> Reactor/Security.
    ("cafeteria_left", "medbay_upper"),
    ("medbay_upper", "medbay"),
    ("medbay_upper", "upper_engine_lower"),
    ("upper_engine_lower", "upper_engine"),
    ("upper_engine_lower", "security"),
    ("upper_engine_lower", "reactor"),
    ("security", "reactor"),
    # South branch: Cafeteria -> Admin/Storage.
    ("cafeteria_south", "admin"),
    ("cafeteria_south", "storage_north"),
    ("admin", "admin_right"),
    ("admin", "storage_north"),
    ("admin_right", "storage_north"),
    # East branch: Cafeteria -> Weapons -> O2 -> Navigation/Shields.
    ("cafeteria_right", "weapons"),
    ("weapons", "weapons_south"),
    ("weapons_south", "o2"),
    ("o2", "o2_lower"),
    ("o2_lower", "navigation"),
    ("o2_lower", "shields_upper"),
    ("shields_upper", "shields"),
    # Shields/Comms -> Storage closes the east/south loop.
    ("shields", "comms_upper"),
    ("comms_upper", "communications"),
    ("communications", "storage_south"),
    # Storage interior and west exit toward Electrical/Lower Engine.
    ("storage_south", "storage_north"),
    ("storage_south", "storage_west"),
    ("storage_north", "storage_west"),
    ("storage_north", "electrical_entry"),
    ("storage_west", "electrical_entry"),
    ("electrical_entry", "lower_engine_right"),
    # Lower Engine -> Security/Reactor branch.
    ("lower_engine_right", "lower_engine"),
    ("lower_engine_right", "lower_engine_upper"),
    ("lower_engine", "lower_engine_upper"),
    ("lower_engine_upper", "security"),
    ("lower_engine_upper", "reactor"),
)


def _distance(a: tuple[float, float], b: tuple[float, float]) -> float:
    return math.hypot(a[0] - b[0], a[1] - b[1])


def _build_skeleton() -> dict[str, list[tuple[str, float]]]:
    graph: dict[str, list[tuple[str, float]]] = {name: [] for name in WAYPOINTS}
    for a, b in EDGES:
        weight = _distance(WAYPOINTS[a], WAYPOINTS[b])
        graph[a].append((b, weight))
        graph[b].append((a, weight))
    return graph


SKELETON = _build_skeleton()


def nearest_skeleton_waypoint(x: float, y: float) -> tuple[str, float]:
    point = (x, y)
    name = min(WAYPOINTS, key=lambda key: _distance(point, WAYPOINTS[key]))
    return name, _distance(point, WAYPOINTS[name])


def skeleton_path(start: str, goal: str) -> list[str]:
    if start == goal:
        return [start]

    frontier: list[tuple[float, str]] = [(0.0, start)]
    cost: dict[str, float] = {start: 0.0}
    parent: dict[str, str | None] = {start: None}

    while frontier:
        current_cost, current = heapq.heappop(frontier)
        if current == goal:
            break
        if current_cost != cost[current]:
            continue
        for neighbor, edge_cost in SKELETON[current]:
            new_cost = current_cost + edge_cost
            if neighbor in cost and new_cost >= cost[neighbor]:
                continue
            cost[neighbor] = new_cost
            parent[neighbor] = current
            heapq.heappush(frontier, (new_cost, neighbor))

    if goal not in parent:
        raise RuntimeError(f"Skeld topology has no route from {start} to {goal}")

    route: list[str] = []
    cursor: str | None = goal
    while cursor is not None:
        route.append(cursor)
        cursor = parent[cursor]
    route.reverse()
    return route


class SkeldNavigator:
    _fair_static_navigation = True
    def __init__(self, sock: socket.socket, *, profile=None):
        from map_profiles import SKELD
        self.profile = profile if profile is not None else SKELD
        self.sock = sock
        self.graph: NavGraph | None = None
        self._cache_identity: dict | None = None
        self._cache_generation = "initial"
        self._connection_id = uuid.uuid4().hex

    def send_line(self, payload: str) -> dict:
        self.sock.sendall((payload + "\n").encode("utf-8"))
        data = b""
        while not data.endswith(b"\n"):
            chunk = self.sock.recv(65536)
            if not chunk:
                raise ConnectionError("bridge disconnected")
            data += chunk
        return json.loads(data.decode("utf-8"))

    def stop(self) -> None:
        try:
            self.send_line(json.dumps({"action": "stop"}))
        except Exception:
            pass

    def state(self) -> dict:
        return self.send_line("state")

    def _require_skeld_state(self, require_movement: bool = True) -> dict:
        state = self.state()
        try:
            if isinstance(state.get('bridge'), dict) and 'protocol' in state['bridge']:
                identity = static_navigation_cache_identity(state, self.profile.key, self._connection_id)
            else:
                identity = navigation_cache_identity(state, self.profile.key, self._connection_id)
        except RuntimeError:
            self.graph = None
            self._cache_identity = None
            self._cache_generation = uuid.uuid4().hex
            raise
        require_telemetry(
            state, "telemetryVersion", TELEMETRY_VERSION,
            "Enhanced map/player telemetry is missing. Rebuild the latest bridge and relaunch Among Us.",
        )

        self_state = state.get("self") if isinstance(state.get("self"), dict) else {}
        game = state.get("game") if isinstance(state.get("game"), dict) else {}

        if state.get("ready") is not True or not self_state:
            self.graph = None
            self._cache_generation = uuid.uuid4().hex
            raise RuntimeError("local player state is not ready")
        if game.get("started") is not True:
            self.graph = None
            self._cache_generation = uuid.uuid4().hex
            raise RuntimeError("start a real match on The Skeld before running this controller")
        if not self.profile.matches(state):
            self.graph = None
            self._cache_generation = uuid.uuid4().hex
            self.profile.require(state)
        if game.get("meeting") is not False:
            self.graph = None
            self._cache_generation = uuid.uuid4().hex
            raise RuntimeError("meeting is active; movement controller is paused")
        if require_movement and self_state.get("canMove") is not True:
            self.graph = None
            self._cache_generation = uuid.uuid4().hex
            raise RuntimeError("local player cannot move right now")
        identity["contextGeneration"] = self._cache_generation
        identity["mapProfile"] = self.profile.identity
        if identity != self._cache_identity:
            self.graph = None
            self._cache_identity = identity
        return state

    def nearby_players(self) -> list[dict]:
        state = self._require_skeld_state(require_movement=False)
        players = fair_view.players(state)
        players.sort(key=lambda p: float(p.get("distance", 9999.0)))
        return players

    def room_info(self) -> dict[str, dict]:
        state = self._require_skeld_state(require_movement=False)
        self_state = state["self"]
        x = float(self_state["x"])
        y = float(self_state["y"])
        result: dict[str, dict] = {}
        for room, (wx, wy) in self.profile.anchors.items():
            result[room] = {
                "x": wx,
                "y": wy,
                "distance": round(math.hypot(wx - x, wy - y), 3),
            }
        return result

    def invalidate_cache(self) -> None:
        self.graph = None
        try:
            CACHE_PATH.unlink()
        except FileNotFoundError:
            pass
        except OSError as exc:
            print(f"WARNING: could not remove Skeld nav cache: {exc}")
            pass

    def _save_cache(self, scan: dict) -> None:
        # Historical serialization seam only; current production routes never call it.
        if self._cache_identity is None:
            return
        global _CACHE_WRITE_WARNING_SHOWN
        try:
            CACHE_PATH.parent.mkdir(parents=True, exist_ok=True)
            CACHE_PATH.write_text(
                json.dumps(
                    {
                        "cacheFormat": CACHE_FORMAT,
                        "bridgeVersion": (self._cache_identity or {}).get("bridgeVersion"),
                        "producerIdentity": self._cache_identity,
                        "map": self.profile.map_type,
                        "savedAtUnix": time.time(),
                        "scan": scan,
                    },
                    ensure_ascii=False,
                    indent=2,
                ),
                encoding="utf-8",
            )
        except OSError as exc:
            if not _CACHE_WRITE_WARNING_SHOWN:
                print(f"WARNING: could not save Skeld nav cache: {exc}")
                _CACHE_WRITE_WARNING_SHOWN = True

    def _try_load_cache(self, x: float, y: float) -> NavGraph | None:
        # Historical parser seam only; ensure_graph/_follow_path now always refuse.
        if self._cache_identity is None:
            return None
        if not CACHE_PATH.exists():
            return None
        try:
            payload = json.loads(CACHE_PATH.read_text(encoding="utf-8"))
            if int(payload.get("cacheFormat", -1)) != CACHE_FORMAT:
                return None
            if (payload.get("bridgeVersion") != self._cache_identity["bridgeVersion"]
                    or payload.get("producerIdentity") != self._cache_identity
                    or payload.get("map") != self.profile.map_type):
                return None
            graph = NavGraph(payload["scan"])
            _, distance = graph.nearest_node(x, y)
            if distance > CACHE_NEAREST_NODE_LIMIT:
                return None
            print(
                f"Loaded cached local Skeld graph: nodes={len(graph.nodes)}, "
                f"nearestLiveNode={distance:.2f}"
            )
            return graph
        except (OSError, KeyError, TypeError, ValueError, json.JSONDecodeError):
            return None

    def request_scan(self) -> dict:
        self.graph = None
        raise RuntimeError("live navigation geometry is unavailable; use static-map own-motion routing")

    def _graph_covers_target(self, graph: NavGraph, tx: float, ty: float) -> bool:
        _, distance = graph.nearest_node(tx, ty)
        return distance <= TARGET_NEAREST_NODE_LIMIT

    def ensure_graph(self, target=None, force_scan=False, recovery_target=None) -> NavGraph:
        self.graph = None
        raise RuntimeError("legacy collision graph execution is unavailable")

    def _follow_path(self, graph, path, **kwargs) -> None:
        raise RuntimeError("legacy collision graph execution is unavailable")

    def _navigate_world_target(self, target, label, *, retry=True, pass_through=False, via=None, state_guard=None, waypoint_radius=None) -> None:
        from fair_navigation import navigate_target
        precision = {} if waypoint_radius is None else {'waypoint_radius': waypoint_radius}
        return navigate_target(self, target, label, retry=retry, pass_through=pass_through, via=via, state_guard=state_guard, **precision)

    def navigate_waypoint(self, waypoint_name: str, retry: bool = True) -> None:
        waypoint_name = self.profile.aliases.get(waypoint_name, waypoint_name)
        self._navigate_world_target(
            self.profile.waypoints[waypoint_name],
            f"waypoint:{waypoint_name}",
            retry=retry,
        )

    def navigate_room(self, room: str, *, state_guard=None) -> None:
        if room not in self.profile.anchors:
            raise ValueError(f"unknown profile room {room!r}")
        # One lifecycle-bound route through the profile's explicit room gateway.
        # No early success from a cached nearby position, and no rebind between
        # individual legs after a role/round/connection transition.
        self._navigate_world_target(self.profile.anchors[room], f"room:{room}",
                                    via=self.profile.gateways[room], state_guard=state_guard)

    def _move_toward_world(self, target: tuple[float, float], max_waypoints: int = 3) -> None:
        graph = self.ensure_graph(target=target)
        state = self._require_skeld_state()
        self_state = state["self"]
        start, _ = graph.nearest_node(float(self_state["x"]), float(self_state["y"]))
        goal, _ = graph.nearest_node(*target)
        path = graph.astar(start, goal)
        self._follow_path(
            graph,
            path,
            max_waypoints=max_waypoints,
            dynamic_target=target,
        )

    def follow_player(self, player_id: int, duration: float = 4.0) -> None:
        deadline = time.monotonic() + duration
        last_seen: tuple[float, float, float] | None = None
        print(f"Following visible player id={player_id} for up to {duration:.1f}s")

        while time.monotonic() < deadline:
            state = self._require_skeld_state()
            if not fair_view.player_view_available(state):
                self.stop()
                print("  player visibility unavailable; stopping follow")
                return
            candidates = fair_view.players(state)
            target_player = next(
                (p for p in candidates if int(p.get("id", -1)) == player_id),
                None,
            )
            now = time.monotonic()
            if target_player is not None:
                if 'x' not in target_player or 'y' not in target_player:
                    self.stop()
                    print("  player position unavailable; stopping follow")
                    return
                last_seen = (
                    float(target_player["x"]),
                    float(target_player["y"]),
                    now,
                )
                label = target_player.get("name", "")
                distance = float(target_player.get("distance", 999.0))
                if distance <= FOLLOW_DISTANCE:
                    self.stop()
                    print(f"  holding near id={player_id} {label!r}; distance={distance:.2f}")
                    time.sleep(0.25)
                    continue
            elif last_seen is None or now - last_seen[2] > 2.0:
                self.stop()
                print(f"  lost sight of player id={player_id}; stopping follow")
                return

            assert last_seen is not None
            target = (last_seen[0], last_seen[1])
            try:
                self._move_toward_world(target, max_waypoints=3)
            except RuntimeError as exc:
                print(f"  follow replanning after: {exc}")
                self.invalidate_cache()
            time.sleep(0.08)

        self.stop()
