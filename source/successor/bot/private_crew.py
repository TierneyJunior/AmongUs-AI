"""Manual Local crew and bounded room approaches. Importing opens no files or sockets."""
from __future__ import annotations

import asyncio
from collections import deque
from dataclasses import dataclass, field
from math import dist, ceil, floor
from time import monotonic
from typing import Callable

from independent_runtime import (IndependentRuntimeSession, MovementCapability,
                                 ParticipantObservation, TaskMarker, TaskRoute)


def _key(obs: ParticipantObservation) -> tuple:
    return (obs.run_id, obs.sidecar_instance_id, obs.controller_instance_id, obs.slot,
            obs.transport_epoch, obs.session_epoch, obs.round_sequence, obs.subject_generation,
            obs.ship_generation, obs.subject, obs.meeting.revision if obs.meeting else 0,
            obs.traversal.revision if obs.traversal else 0, obs.task_assignment,
            obs.general_options.role_id if obs.general_options else None)


@dataclass
class Approach:
    """A single guest's immutable destination and bounded local detour history."""
    key: tuple
    route: TaskRoute
    waypoint: int = 0
    detours: int = 0
    missed: int = 0
    recent: deque = field(default_factory=lambda: deque(maxlen=12))
    marker: TaskMarker | None = None

    def choose(self, cap: MovementCapability) -> tuple[int, int, int] | str:
        if (not cap.available or cap.clear_axes is None or cap.x is None or cap.y is None
                or not cap.speed or not cap.routes):
            return 'unavailable'
        current = next((r for r in cap.routes if (r.task_id, r.map_index, r.room) ==
                   (self.route.task_id, self.route.map_index, self.route.room)), None)
        if current is None:
            return 'objective_changed'
        here = cap.x, cap.y
        marker = current.marker
        if self.marker and (not marker or self.marker.below != marker.below or
                self.marker.radius != marker.radius or
                dist((self.marker.x, self.marker.y), (marker.x, marker.y)) > .005):
            return 'marker_changed'
        if marker:
            self.marker = marker
            gap = dist(here, (marker.x, marker.y))
            if gap > 8:
                return 'marker_changed'
            if gap + .03 <= marker.radius and (not marker.below or cap.y + .03 < marker.y):
                return 'marker_in_range'
            point = marker.x, marker.y - (min(.2, marker.radius * .6) if marker.below else 0)
        else:
            while self.waypoint < len(self.route.points):
                point = self.route.points[self.waypoint]
                if dist(here, point) > .20:
                    break
                self.waypoint += 1
                self.detours = self.missed = 0
                self.recent.clear()
            else:
                return 'waypoint_reached'
        delta = point[0] - cap.x, point[1] - cap.y
        axes = ((1, -1, 0), (2, 1, 0), (4, 0, -1), (8, 0, 1))
        candidates = []
        for bit, dx, dy in axes:
            if not cap.clear_axes & bit:
                continue
            closing = dx * delta[0] + dy * delta[1]
            tenths = min(3, floor(cap.speed), max(1, round(10 * closing)))
            endpoint = cap.x + dx * tenths / 10, cap.y + dy * tenths / 10
            if any(dist(endpoint, old) < .08 for old in self.recent):
                continue
            gap = dist(endpoint, point)
            candidates.append((gap, bit, dx, dy, tenths))
        if not candidates:
            return 'blocked'
        gap, _, dx, dy, tenths = min(candidates)
        if gap >= dist(here, point):
            if self.missed == 0:
                self.missed = 1
                return 'refresh'
            if marker or self.detours >= 4:
                return 'blocked'
            self.detours += 1
        self.missed = 0
        return dx, dy, min(100, ceil(100 * tenths / cap.speed))


@dataclass
class Journey:
    key: tuple
    deadline: float
    approach: Approach | None = None
    avoided: set[int] = field(default_factory=set)
    sent: int = 0
    refusals: int = 0
    waiting_since: float | None = None


class PrivateCrew:
    """One serialized operator, one independent journey per participating guest."""
    def __init__(self, session: IndependentRuntimeSession, event: Callable[[str, str], None]):
        if session.config.private_host_pid is None:
            raise ValueError('A private host is required')
        self.session = session
        self.event = event
        self.owned: dict[str, None] = {}
        self.next_label = 1
        self.journeys: dict[str, Journey] = {}
        self.queue: deque[str] = deque()

    async def add(self, count: int, interrupted: Callable[[], bool] = lambda: False) -> int:
        """One manual batch. Stop at the first shortfall. No delayed replacement."""
        if type(count) is not int or not 1 <= count <= 14:
            raise ValueError('Choose 1 to 14 clients')
        confirmed = 0
        for _ in range(count):
            lobby = await self.session.lobby()
            if interrupted() or not lobby.available or lobby.addable == 0:
                break
            slot = f'guest-{self.next_label:03d}'
            if not await self.session.add_actor(slot):
                break
            self.next_label += 1
            self.owned[slot] = None
            self.event(slot, 'connecting')
            match = getattr(self.session.config, 'private_match', False)
            deadline = monotonic() + (16 if match else 8)
            while monotonic() < deadline:
                if interrupted():
                    return confirmed
                lobby = await self.session.lobby()
                snapshot = self.session.snapshots.get(slot)
                if snapshot and snapshot.state == 'terminal':
                    self.event(slot, 'disconnected')
                    return confirmed
                if match:
                    current = await self.session.match_view(slot)
                    await self.join_view(current, lobby, interrupted)
                    if current['lost_host'] or current['closed'] or current['fault']:
                        self.event(slot, 'disconnected')
                        return confirmed
                    if not current['owned'] or current['status'] != 'lobby':
                        await asyncio.sleep(.1)
                        continue
                if lobby.available and lobby.active == lobby.confirmed == len(self.owned):
                    confirmed += 1
                    self.event(slot, 'host_confirmed')
                    break
                await asyncio.sleep(.1)
            else:
                self.event(slot, 'join_unconfirmed')
                break
        return confirmed

    async def join_view(self, frame, lobby, interrupted):
        """A live crew can collect admission receipts while the operator waits."""
        pass

    async def remove(self, slot: str) -> bool:
        if slot not in self.owned or not (await self.session.lobby()).available:
            return False
        self.pause(slot)
        drained = await self.session.stop_actor(slot)
        if drained:
            del self.owned[slot]
        self.event(slot, 'drained' if drained else 'cleanup_unconfirmed')
        return drained

    def start_route(self, slot: str) -> bool:
        obs = self.session.observations.get(slot)
        if (slot not in self.owned or slot in self.journeys or not obs or not obs.available
                or not obs.task_assignment or not obs.subject or obs.general_options and obs.general_options.dead):
            return False
        self.journeys[slot] = Journey(_key(obs), monotonic() + 120)
        self.queue.append(slot)
        self.event(slot, 'requested_room_approach')
        return True

    def pause(self, slot: str, reason: str = 'paused') -> None:
        if self.journeys.pop(slot, None) is not None:
            if slot in self.queue:
                self.queue.remove(slot)
            self.event(slot, reason)

    async def tick(self) -> None:
        """At most one proposal for one guest. A missing endpoint never causes a resend."""
        if not self.queue:
            return
        slot = self.queue[0]
        self.queue.rotate(-1)
        job = self.journeys[slot]
        now = monotonic()
        if now >= job.deadline or job.sent >= 128 or job.refusals >= 3:
            self.pause(slot, 'budget_exhausted')
            return
        cap = await self.session.movement_capability(slot)
        obs = self.session.observations.get(slot)
        if (not obs or not obs.available or _key(obs) != job.key or
                obs.general_options and obs.general_options.dead):
            self.pause(slot, 'observation_changed')
            return
        if not cap.available:
            if job.waiting_since is None:
                job.waiting_since = now
            elif now - job.waiting_since >= 3:
                self.pause(slot, 'settled_pose_unconfirmed')
            return
        if (cap.observation_revision != obs.observation_revision or
                cap.controller_instance_id != obs.controller_instance_id or
                (monotonic() - now) * 1000 >= cap.valid_for_ms):
            job.refusals += 1
            return
        job.waiting_since = None
        if job.approach is None:
            route = next((r for r in cap.routes if r.task_id not in job.avoided), None)
            if route is None:
                self.pause(slot, 'no_supported_destination')
                return
            job.approach = Approach(job.key, route)
        plan = job.approach
        step = plan.choose(cap)
        if step == 'refresh':
            return
        if step == 'blocked' and len(job.avoided) < 2:
            job.avoided.add(plan.route.task_id)
            job.approach = None
            self.event(slot, 'blocked_change_destination')
            return
        if isinstance(step, str):
            self.pause(slot, step)
            return
        result = await self.session.propose_movement(obs, *step, permission_epoch=cap.permission_epoch)
        if result.status == 'attempt_returned':
            plan.recent.append((cap.x, cap.y))
            job.sent += 1
            job.refusals = 0
            job.waiting_since = monotonic()
            self.event(slot, 'step_attempted')
        elif result.status == 'unknown' or result.reason == 'send_failed':
            self.pause(slot, result.reason)
        else:
            job.refusals += 1
            self.event(slot, result.reason)
