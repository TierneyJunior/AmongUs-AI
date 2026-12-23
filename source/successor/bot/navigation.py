from __future__ import annotations

import heapq
import math
from dataclasses import dataclass

# Must match bridge/NavScanner direction bit order.
DIRECTIONS: tuple[tuple[int, int], ...] = (
    (0, 1),    # N
    (1, 1),    # NE
    (1, 0),    # E
    (1, -1),   # SE
    (0, -1),   # S
    (-1, -1),  # SW
    (-1, 0),   # W
    (-1, 1),   # NW
)


@dataclass(frozen=True)
class NavNode:
    gx: int
    gy: int
    x: float
    y: float
    mask: int

    @property
    def key(self) -> tuple[int, int]:
        return (self.gx, self.gy)


class NavGraph:
    def __init__(self, scan: dict):
        if not scan.get("ready"):
            raise ValueError(f"navigation scan is not ready: {scan.get('error')}")

        self.scan_id = int(scan["scanId"])
        self.cell_size = float(scan["cellSize"])
        self.origin = (float(scan["originX"]), float(scan["originY"]))
        self.clearance = float(scan.get("clearance", 0.0))
        self.truncated = bool(scan.get("truncated", False))

        self.nodes: dict[tuple[int, int], NavNode] = {}
        for raw in scan.get("nodes", []):
            node = NavNode(
                gx=int(raw["gx"]),
                gy=int(raw["gy"]),
                x=float(raw["x"]),
                y=float(raw["y"]),
                mask=int(raw["mask"]),
            )
            self.nodes[node.key] = node

        if (0, 0) not in self.nodes:
            raise ValueError("scan does not contain start node (0, 0)")

    def neighbors(self, key: tuple[int, int]):
        node = self.nodes[key]
        for index, (dx, dy) in enumerate(DIRECTIONS):
            if not (node.mask & (1 << index)):
                continue
            neighbor_key = (key[0] + dx, key[1] + dy)
            neighbor = self.nodes.get(neighbor_key)
            if neighbor is None:
                continue
            cost = math.sqrt(2.0) if dx and dy else 1.0
            yield neighbor_key, cost

    def farthest_node(self, start: tuple[int, int] = (0, 0)) -> tuple[int, int]:
        sx, sy = start
        return max(
            self.nodes,
            key=lambda key: (key[0] - sx) ** 2 + (key[1] - sy) ** 2,
        )

    def nearest_node(self, x: float, y: float) -> tuple[tuple[int, int], float]:
        """Return the closest graph node to a live world-space position."""
        key = min(
            self.nodes,
            key=lambda candidate: (
                self.nodes[candidate].x - x
            ) ** 2 + (
                self.nodes[candidate].y - y
            ) ** 2,
        )
        node = self.nodes[key]
        return key, math.hypot(node.x - x, node.y - y)

    def named_destinations(self) -> dict[str, tuple[int, int]]:
        """Derive stable human-readable destinations from discovered geometry.

        These are intentionally geometric rather than hard-coded world coordinates,
        so the same code continues to work when the scan origin changes.
        """
        nodes = list(self.nodes.values())
        center_x = sum(node.x for node in nodes) / len(nodes)
        center_y = sum(node.y for node in nodes) / len(nodes)
        min_x = min(node.x for node in nodes)
        max_x = max(node.x for node in nodes)
        min_y = min(node.y for node in nodes)
        max_y = max(node.y for node in nodes)
        x_span = max(max_x - min_x, 1e-6)
        y_span = max(max_y - min_y, 1e-6)

        def nearest_to(px: float, py: float) -> tuple[int, int]:
            node = min(nodes, key=lambda n: (n.x - px) ** 2 + (n.y - py) ** 2)
            return node.key

        def best(score) -> tuple[int, int]:
            return max(nodes, key=score).key

        def nx(node: NavNode) -> float:
            return (node.x - center_x) / x_span

        def ny(node: NavNode) -> float:
            return (node.y - center_y) / y_span

        # For cardinal destinations, prefer an extreme point that is not needlessly
        # far from the center on the perpendicular axis.
        top = max(nodes, key=lambda n: (n.y, -abs(n.x - center_x))).key
        bottom = min(nodes, key=lambda n: (n.y, abs(n.x - center_x))).key
        left = min(nodes, key=lambda n: (n.x, abs(n.y - center_y))).key
        right = max(nodes, key=lambda n: (n.x, -abs(n.y - center_y))).key

        return {
            "center": nearest_to(center_x, center_y),
            "top": top,
            "bottom": bottom,
            "left": left,
            "right": right,
            "top_left": best(lambda n: ny(n) - nx(n)),
            "top_right": best(lambda n: ny(n) + nx(n)),
            "bottom_left": best(lambda n: -ny(n) - nx(n)),
            "bottom_right": best(lambda n: -ny(n) + nx(n)),
        }

    def astar(
        self,
        start: tuple[int, int],
        goal: tuple[int, int],
    ) -> list[tuple[int, int]]:
        if start not in self.nodes:
            raise ValueError(f"start node {start} is missing")
        if goal not in self.nodes:
            raise ValueError(f"goal node {goal} is missing")

        def heuristic(key: tuple[int, int]) -> float:
            dx = goal[0] - key[0]
            dy = goal[1] - key[1]
            # Octile distance: admissible for 8-neighbor movement.
            a = min(abs(dx), abs(dy))
            b = max(abs(dx), abs(dy))
            return math.sqrt(2.0) * a + (b - a)

        frontier: list[tuple[float, int, tuple[int, int]]] = []
        serial = 0
        heapq.heappush(frontier, (heuristic(start), serial, start))

        came_from: dict[tuple[int, int], tuple[int, int] | None] = {start: None}
        cost_so_far: dict[tuple[int, int], float] = {start: 0.0}

        while frontier:
            _, _, current = heapq.heappop(frontier)
            if current == goal:
                break

            for neighbor, edge_cost in self.neighbors(current):
                new_cost = cost_so_far[current] + edge_cost
                if neighbor in cost_so_far and new_cost >= cost_so_far[neighbor]:
                    continue

                cost_so_far[neighbor] = new_cost
                came_from[neighbor] = current
                serial += 1
                heapq.heappush(
                    frontier,
                    (new_cost + heuristic(neighbor), serial, neighbor),
                )

        if goal not in came_from:
            raise RuntimeError(f"A* could not reach {goal} from {start}")

        path: list[tuple[int, int]] = []
        current: tuple[int, int] | None = goal
        while current is not None:
            path.append(current)
            current = came_from[current]
        path.reverse()
        return path

    def world_position(self, key: tuple[int, int]) -> tuple[float, float]:
        node = self.nodes[key]
        return (node.x, node.y)

    def render_ascii(
        self,
        path: list[tuple[int, int]] | None = None,
        start: tuple[int, int] = (0, 0),
        goal: tuple[int, int] | None = None,
    ) -> str:
        keys = self.nodes.keys()
        min_x = min(k[0] for k in keys)
        max_x = max(k[0] for k in keys)
        min_y = min(k[1] for k in keys)
        max_y = max(k[1] for k in keys)
        route = set(path or [])

        rows: list[str] = []
        for gy in range(max_y, min_y - 1, -1):
            chars: list[str] = []
            for gx in range(min_x, max_x + 1):
                key = (gx, gy)
                if key == start:
                    char = "S"
                elif goal is not None and key == goal:
                    char = "G"
                elif key in route:
                    char = "*"
                elif key in self.nodes:
                    char = "."
                else:
                    char = "#"
                chars.append(char)
            rows.append("".join(chars))
        return "\n".join(rows)
