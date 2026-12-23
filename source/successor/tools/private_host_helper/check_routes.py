"""Offline checks for task evidence, bounded movement and manual population."""
import asyncio
from dataclasses import replace
from pathlib import Path
from types import SimpleNamespace
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / 'bot'))
from independent_runtime import (IndependentRuntimeError, MovementCapability, OwnSubject,
    OwnTaskAssignment, OwnTaskAssignmentEntry, ParticipantObservation, PrivateLobby, _task_routes)
from private_crew import Approach, PrivateCrew


def route(index):
    return dict(task_id=0, map_index=index, room='admin_door', points=[[0, 0], [2.6, -7.1]], marker=None)


assignment = OwnTaskAssignment(1, 9, (OwnTaskAssignmentEntry(0, 0),))
routes = _task_routes([route(0)], assignment)


class Example:
    config = SimpleNamespace(private_host_pid=1)

    def __init__(self):
        self.observations = {}
        self.snapshots = {}
        self.calls = []
        self.moves = []

    async def lobby(self):
        n = len(self.calls)
        # One human takes the last seat between requested additions.
        return PrivateLobby(True, 4, 4 if n == 2 else n + 1, n, n, 0 if n == 2 else 3 - n)

    async def add_actor(self, slot):
        self.calls.append(slot)
        self.observations[slot] = ParticipantObservation('run', 'sidecar', slot, slot,
            1, 1, 1, 1, 1, 1, True, OwnSubject(len(self.calls), len(self.calls), 3, 4, 5),
            None, None, assignment, None, None, None, True, False)
        return True

    async def movement_capability(self, slot):
        return MovementCapability(slot, slot, 1, 1, 1, 1, 1, 1, True, True, slot, 150,
                                  (), 0, 0, 2, 30, 4, routes)

    async def propose_movement(self, obs, dx, dy, duration, permission_epoch):
        assert self.observations[obs.slot] is obs and obs.slot == permission_epoch
        assert (dx, dy, duration) == (0, -1, 100)
        self.moves.append(obs.slot)
        return SimpleNamespace(status='attempt_returned')


async def check():
    for bad in ([route(1)], [route(0), route(0)], [dict(route(0), points=[[float('nan'), 0]])]):
        try:
            _task_routes(bad, assignment)
        except IndependentRuntimeError:
            continue
        raise AssertionError('Invalid path accepted')
    session = Example()
    crew = PrivateCrew(session, lambda *args: None)
    assert await crew.add(4) == 2 and len(session.calls) == 2
    a, b = session.calls
    near = _task_routes([dict(route(0), points=[[0, 0]],
        marker=dict(x=0, y=0, radius=.5, below=True))], assignment)
    leg = Approach((), routes[0])
    sample = await session.movement_capability(a)
    assert leg.choose(replace(sample, routes=near)) == (0, -1, 100)
    assert leg.choose(replace(sample, routes=near, y=-.2)) == 'marker_in_range'
    assert leg.choose(sample) == 'marker_changed'
    assert crew.start_route(a) and crew.start_route(b)
    await crew.tick()
    await crew.tick()
    assert session.moves == [a, b]
    session.observations[a] = replace(session.observations[a], round_sequence=2)
    await crew.tick()
    assert a not in crew.journeys and b in crew.journeys and len(session.moves) == 2
    crew.pause(b)
    await crew.tick()
    assert not crew.queue and len(session.moves) == 2
    print('PASS manual shortfall, assignment mismatch, route bounds, guest isolation, round reset and pause')


if __name__ == '__main__':
    asyncio.run(check())
