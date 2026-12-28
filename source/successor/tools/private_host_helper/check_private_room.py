"""Windows-only synthetic room smoke check. A full room prevents any network client allocation."""
import asyncio
import json
import ctypes
import mmap
from pathlib import Path
import shutil
import struct
from dataclasses import replace
import sys
from uuid import uuid4

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / 'bot'))
from independent_runtime import IndependentRuntimeConfig, IndependentRuntimeSession, IndependentRuntimeError


def completed_choices():
    from tempfile import TemporaryDirectory
    from private_match import Journal
    with TemporaryDirectory() as root:
        journal = Journal(Path(root)/'results', {})
        frame = dict(slot='one',generation=1,round=1,phase='playing',status='ready',owned=True,
                     fault='',occupied=3,capacity=15,ready_requested=True)
        def receive(kind, action, outcome='confirmed'):
            entry = dict(round=1, action=action, kind=kind, tick=1, outcome=outcome,
                         detail='arrival' if kind in ('roam','to_task') else '')
            journal.observe(dict(frame,events=[entry]))
        def propose(kind, action, source):
            journal.record(frame['slot'],round=1,action=action,kind=kind,source=source,
                           event='ballot' if kind=='vote' else 'destination',outcome='queued')
        try:
            receive('ready',0,'sent')
            propose('vote',1,'qwen')
            receive('vote',1,'blocked')
            propose('vote',2,'deadline')
            receive('vote',2)
            propose('vote',3,'qwen')
            receive('vote',3)
            propose('roam',4,'model')
            receive('move',4)
            receive('roam',4)
            propose('to_task',5,'plan')
            receive('to_task',5)
            propose('roam',6,'model')
            receive('roam',6,'cancelled')
            propose('roam',7,'model')
            frame['generation'] += 1
            receive('roam',7)
            receive('task',8)
            receive('chat',9)
            receive('chat',10)
            frame['slot'] = 'unfinished'
            receive('chat',11)
            receive('vote',12)
            assert journal.debrief() == (0,)*10
            frame['slot'] = 'one'
            receive('end',13)
            assert journal.debrief() == (1,1,1,2,2,0,1,1,3,2)
        finally:
            journal.log.close()
    print('PASS last round model choices, separate motion, stale generation, fallback and unfinished guests')


def controls():
    from private_ingame import LocalControls, REQUEST, STATUS, RECAP, LANE_SIZE, selection
    from types import SimpleNamespace
    from threading import Event
    from queue import Queue
    room = (2, 15, 1, 31, 999)
    calls = []
    op = SimpleNamespace(current=dict(stage='paused', lobby=True, active=1, free=13,
        slots={'guest-001': dict(label='EHRAI02', closed=False)}, model={'model': 'qwen3:0.6b'}),
        executing=Event(), commands=Queue(), interrupt=Event(), stop=Event(),
        submit=lambda command: calls.append(command) is None)
    assert selection(op, 1, 14, room, 31) is None and selection(op, 1, 1, room, 29) is None
    assert selection(op, 9, 3, room, 31) == 'language hybrid' and selection(op, 9, 4, room, 31) is None
    from private_models import LFM, WRITER, MIXED
    op.current['controls'] = dict(options=(WRITER, LFM, MIXED), lobby_voice=LFM, meeting_voice=MIXED,
                                  can_save=True, brain_mask=15)
    assert selection(op, 10, 2, room, 31) == 'voice lobby_voice 2'
    assert selection(op, 11, 0, room, 31) == 'voice meeting_voice 0'
    assert selection(op, 12, 0, room, 31) == 'remember'
    for number in (10, 11, 12):
        for wrong in (-1, 3, 99):
            assert selection(op, number, wrong, room, 31) is None
        assert selection(op, number, 0, room, 99) is None
        for key, value in [('stage', 'running'), ('pending', 1), ('batch', 2)]:
            op.current[key] = value
            assert selection(op, number, 0, room, 31) is None
            op.current[key] = 'paused' if key == 'stage' else 0
    assert selection(op, 4, 1, room, 31) is None and selection(op, 4, 2, room, 31) == 'remove EHRAI02'
    assert selection(op, 6, 10, room, 31) is None and selection(op, 99, 0, room, 31) is None
    assert selection(op, 7, 2, room, 31) == 'pace lively' and selection(op, 7, -1, room, 31) is None
    op.executing.set()
    assert selection(op, 1, 3, room, 31) is None and selection(op, 2, 0, room, 31) == 'pause'
    op.executing.clear()
    channel = LocalControls(543, str(uuid4()))
    assert not channel.opened()
    with mmap.mmap(-1, LANE_SIZE, tagname=channel.name) as lane:
        try:
            now = channel.k.GetTickCount64()
            for seq, tick in ((1, now), (2, now - 1500), (4, now), (4, now)):
                REQUEST.pack_into(lane, 0, seq, tick, 31, 3, 1, 5)
                assert channel.tick(op, room, 1800)
            seq, at, ack, session, *values = STATUS.unpack_from(lane, 64)
            assert seq == 8 and ack == 4 and session == 31 and values[15:17] == [2, -1] and values[10:12] == [1, 2]
            assert values[0] == 3 and values[17:22] == [15, 3, 36, 1, 2]
            assert [item.rstrip(b'\0') for item in values[-2:]] == [b'LFM 1.2B', b'Mixed']
            assert STATUS.size + RECAP.size == LANE_SIZE-64 == 208 and calls == ['add-run 5']
            for n, (button, value) in enumerate(((10, 2), (11, 0), (12, 0)), 3):
                REQUEST.pack_into(lane, 0, n*2, now, 31, 3, button, value)
                assert channel.tick(op, room, 1800)
            assert calls[1:] == ['voice lobby_voice 2', 'voice meeting_voice 0', 'remember']
            recap = (1, 3, 11, 9, 4, 2, 3, 3, 16, 6)
            op.current['debrief'] = recap
            REQUEST.pack_into(lane, 0, 14, now, 31, 2, 1, 1)
            assert channel.tick(op, room, 1600) and len(calls) == 4
            assert RECAP.unpack_from(lane, 232) == recap
            for index, value in [(1,15), (3,2), (6,4), (7,5), (8,5), (9,-1)]:
                wrong = list(recap)
                wrong[index] = value
                op.current['debrief'] = tuple(wrong)
                assert channel.tick(op, room, 1600)
                assert not any(RECAP.unpack_from(lane, 232))
            op.current['debrief'] = recap
            from time import monotonic
            op.current.update(return_since=monotonic()-47, lobby=False)
            assert channel.tick(op, None, 1600) and 51 <= STATUS.unpack_from(lane, 64)[20] <= 53
            assert not any(RECAP.unpack_from(lane, 232))
            op.current = dict(stage='stopped', stop_reason='return-timeout')
            assert channel.tick(op, None, 0) and STATUS.unpack_from(lane, 64)[20] == -2
            from private_match import Operator
            for cause, code in [('resource-limit', -3), ('time-limit', -4), ('game-exit', -1)]:
                op.stop.clear()
                Operator.host_stop(op, cause)
                Operator.host_stop(op, 'game-exit')
                assert op.stop.is_set() and op.stop_reason == cause
                op.current.update(stop_reason=op.stop_reason)
                assert channel.tick(op, None, 0) and STATUS.unpack_from(lane, 64)[20] == code
        finally:
            channel.close()
    print('PASS private controls, occupied seats, stale/torn/duplicate requests and busy pause')


async def negative_stop(cfg):
    # Only a synthetic child and a pipe. A valid negative reply must leave
    # enough time for a normal nonzero exit, without asserting a clean drain.
    child = """
import json, sys, time
stop = json.loads(sys.stdin.readline())
assert stop['type'] == 'stop'
print(json.dumps(dict(version=2, type='stopped', request_id=stop['request_id'], drained=False)), flush=True)
time.sleep(.15)
sys.exit(1)
"""
    session = IndependentRuntimeSession(cfg)
    session._process = await asyncio.create_subprocess_exec(
        sys.executable, '-I', '-S', '-B', '-c', child, stdin=asyncio.subprocess.PIPE,
        stdout=asyncio.subprocess.PIPE, stderr=asyncio.subprocess.PIPE)
    session._read_task = asyncio.create_task(session._read_stdout())
    session._stderr_task = asyncio.create_task(session._drain_stderr())
    session._started = True
    cleanup = await session.close()
    assert session.failure == 'source-drain-unconfirmed' and not cleanup.source_drain_confirmed
    assert cleanup.process_exited and cleanup.streams_completed and cleanup.returncode == 1
    assert not cleanup.forced_termination and await session.close() == cleanup
    print('PASS negative stop receipt remains a failure and permits orderly nonzero exit')


async def main(dll):
    run = uuid4()
    pid = ctypes.windll.kernel32.GetCurrentProcessId()
    tick = ctypes.windll.kernel32.GetTickCount64
    tick.restype = ctypes.c_uint64
    cfg = IndependentRuntimeConfig(Path(shutil.which('dotnet')), dll, str(run), '127.0.0.1', 22023,
                                  (), 14, True, True, request_timeout=12, shutdown_timeout=5,
                                  private_host_pid=pid)
    await negative_stop(cfg)
    # Header, two lanes per guest, personal views and optional map modules.
    with mmap.mmap(-1, 256 * 29 + 65536 * 14 + 2048, tagname=fr'Local\EhrAiRoom6-{pid}-{run.hex}') as mm:
        state = [5, 5, 1, 0]
        def write():
            seq = struct.unpack_from('<q', mm)[0]
            struct.pack_into('<q', mm, 0, seq + 1)
            seats, occupied, phase, age = state
            struct.pack_into('<qiiiiiiI4xqii', mm, 8, tick() - age, pid, 6, 11, seats, occupied, phase, 0, 0,
                             occupied, 11)
            struct.pack_into('<q', mm, 120, 1)
            struct.pack_into('<q', mm, 0, seq + 2)

        async def publish():
            while True:
                write()
                await asyncio.sleep(.02)

        write()
        task = asyncio.create_task(publish())
        owner = IndependentRuntimeSession(cfg)
        try:
            await owner.start()
            full = await owner.lobby()
            assert full.available and full.occupied == full.capacity == 5 and full.addable == 0
            assert not await owner.add_actor('denied') and not owner.snapshots
            other = IndependentRuntimeSession(cfg)
            try:
                await other.start()
            except IndependentRuntimeError:
                pass
            else:
                raise AssertionError('Two operators could write the same map')
            finally:
                assert (await other.close()).process_exited
            for seats, occupied, expected in ((10, 3, 7), (10, 4, 6), (15, 1, 14)):
                state[:2] = seats, occupied
                write()
                assert (await owner.lobby()).addable == expected
                assert not owner.snapshots
            for phase, age in ((4, 0), (5, 0), (1, 1000)):
                state[2:] = phase, age
                write()
                assert not (await owner.lobby()).available
                assert not await owner.add_actor('blocked') and not owner.snapshots
        finally:
            cleanup = await owner.close()
            if cleanup.source_drain_confirmed and (dll.parents[3] / 'candidate.json').is_file():
                state[:] = 5, 5, 1, 0
                write()
                console = Path(__file__).resolve().parents[2] / 'bot' / 'private_crew_console.py'
                child = await asyncio.create_subprocess_exec(sys.executable, '-I', '-S', '-B', str(console),
                    '--build', str(dll.parents[3]), '--pid', str(pid), '--run-id', str(run),
                    '--confirm-private-local', stdin=asyncio.subprocess.PIPE, stdout=asyncio.subprocess.PIPE,
                    stderr=asyncio.subprocess.STDOUT)
                try:
                    async with asyncio.timeout(15):
                        banner = await child.stdout.readline()
                        prompt = await child.stdout.readline()
                        assert b'Commands' in prompt, (banner, prompt)
                        child.stdin.write(b'status\n')
                        await child.stdin.drain()
                        line = await child.stdout.readline()
                        assert b'occupied=5' in line and b'addable=0' in line, line
                        output, _ = await child.communicate(b'stop\n')
                        assert child.returncode == 0 and b"'source_drain': True" in output, output
                        print('PASS candidate console startup, full-room status, stop and cleanup receipt')
                finally:
                    if child.returncode is None:
                        child.kill()
                        await child.wait()
                from private_panel import _LobbyReady, _lobby_sample, read_lobby
                from private_match import Operator
                from threading import Thread
                write()
                assert read_lobby(pid, str(run)) == (5, 5)
                sample = _lobby_sample(pid, str(run))
                assert sample[:4] == (5, 5, 11, 1)
                gate = _LobbyReady()
                def fresh(t):
                    return gate.update((*sample[:4], t))
                # A single frame, then a load stall, must never trigger attachment.
                assert not fresh(1000) and not fresh(1000) and not fresh(1257)
                assert not fresh(1834) and not fresh(2100) and not fresh(2370)
                assert fresh(2600)
                assert not fresh(2500)
                for changed in (None, (), (4, 5, 11, 1, 2650), (5, 10, 11, 1, 2650),
                                (5, 5, 12, 1, 2650), (5, 5, 11, 2, 2650)):
                    gate = _LobbyReady()
                    assert not fresh(2000) and not fresh(2300) and not fresh(2600)
                    assert not gate.update(changed)
                    assert not fresh(2700) and not fresh(3000) and not fresh(3300)
                    assert fresh(3450)
                for phase, age in ((4, 0), (1, 1000)):
                    state[2:] = phase, age
                    write()
                    assert not gate.update(_lobby_sample(pid, str(run)))
                    assert read_lobby(pid, str(run)) is None
                state[2:] = 1, 0
                write()
                print('PASS first-frame stall, changed lobby, stale sample and steady lobby recovery')
                test = dll.parents[3] / 'checks' / ('zero-guests-' + uuid4().hex)
                operator = Operator(dll.parents[3], pid, str(run), test, 'off', 25)
                thread = Thread(target=operator.work)
                thread.start()
                async def expect(stage):
                    async with asyncio.timeout(6):
                        while operator.current.get('stage') != stage:
                            assert not operator.done.is_set(), operator.current
                            await asyncio.sleep(.05)
                try:
                    await expect('paused')
                    assert not operator.current['free'] and operator.current['active'] == 0
                    assert operator.submit('start')
                    await expect('running')
                    assert operator.submit('pause')
                    await expect('paused')
                finally:
                    operator.submit('stop')
                    await asyncio.to_thread(thread.join, 10)
                assert operator.current['stage'] == 'stopped', operator.current
                receipt = json.loads((test / 'cleanup.json').read_text(encoding='utf-8'))
                assert receipt['source_drain'] and receipt['model_stopped'] and not receipt['forced']
                print('PASS Classic panel owner, zero guest start, pause and stop')
            state[:] = 5, 5, 1, 0
            write()
            match = IndependentRuntimeSession(replace(cfg, private_match=True))
            try:
                await match.start()
                assert not await match.match_run(False)
                state[:] = 10, 2, 1, 0
                for occupied, phase, age in ((2, 1, 0), (1, 4, 0), (1, 5, 0), (1, 1, 800)):
                    state[1:] = occupied, phase, age
                    write()
                    assert not await match.choose_lobby_seats(15)
                    assert struct.unpack_from('<q', mm, 192)[0] == 0
                state[:] = 10, 1, 1, 0
                write()
                assert await match.match_run(True)
                assert not await match.choose_lobby_seats(15)
                assert struct.unpack_from('<q', mm, 192)[0] == 0
                assert not await match.match_run(False)
                # No receipt, no confirmation, no automatic retry.
                assert not await match.choose_lobby_seats(15)
                assert struct.unpack_from('<qq', mm, 192) == (4, 0)
                action = asyncio.create_task(match.choose_lobby_seats(15))
                async with asyncio.timeout(1):
                    while struct.unpack_from('<q', mm, 192)[0] != 6:
                        await asyncio.sleep(.005)
                stamp, session, round_id, process, host, old, target = struct.unpack_from('<qqqiiii', mm, 200)
                assert (session, round_id, process, host, old, target) == (1, 0, pid, 11, 10, 15)
                struct.pack_into('<qqi', mm, 144, 1, stamp, 15)
                struct.pack_into('<q', mm, 144, 2)
                await asyncio.sleep(.05)
                assert not action.done(), 'A receipt alone is not a new capacity observation'
                state[0] = 15
                write()
                assert await action and (await match.lobby()).addable == 14
                assert struct.unpack_from('<qq', mm, 192) == (8, 0)
                print('PASS manual solo resize, refused joins/countdown/play/stale, exact receipt plus new observation')
                state[:] = 5, 5, 1, 0
                write()
                assert not await match.add_actor('full')
                state[:] = 5, 0, 0, 0
                write()
                closed = await match.lobby()
                assert not closed.available and closed.authority == 'closed'
                state[:] = 5, 5, 1, 0
                write()
                assert (await match.lobby()).authority == 'closed'
            finally:
                assert (await match.close()).source_drain_confirmed
            task.cancel()
            await asyncio.gather(task, return_exceptions=True)
        assert cleanup.source_drain_confirmed and not cleanup.forced_termination, cleanup
        print('PASS synthetic room, exclusive operator, capacity changes, full/meeting/stale refusals, host exit and clean stop')


def views(path):
    """Consume synthetic C# views using the same size, depth and identity checks as play."""
    from types import SimpleNamespace
    from independent_runtime import _decode, MAX_FRAME
    run = str(uuid4())
    session = SimpleNamespace(config=SimpleNamespace(run_id=run), _match_owners={})
    base = {'type', 'version', 'request_id'}
    def consume(raw, **settings):
        frame = dict(version=2, type='match_view', request_id=1, slot='guest-001', label='EHRAI01',
                     run_id=run, generation=1, owner='a'*32, round=1, phase='playing', status='active',
                     room=dict(occupied=3, capacity=15, map=0, mode=1), owned=True, ready_requested=True,
                     paused=False, closed=False, lost_host=False, fault='', permission='b'*32, events=[], speech=[], lobby_voice=None)
        frame['room'].update(settings)
        wire = json.dumps(frame, separators=(',', ':')).encode()[:-1] + b',"view":' + raw + b'}'
        assert len(wire) <= MAX_FRAME
        return IndependentRuntimeSession._personal_view(session, _decode(wire), base)['view']

    samples = [line[10:] for line in path.read_bytes().splitlines() if line.startswith(b'TEST-VIEW ')]
    idle, here, active = map(consume, samples)
    decks = [line[9:] for line in path.read_bytes().splitlines() if line.startswith(b'TEST-MAP ')]
    assert len(decks) == 1
    deck = consume(decks[0])
    for change in [dict(map=-1), dict(map=256), dict(mode=True), dict(mode=19), dict(roles=[])]:
        try:
            consume(decks[0], **change)
        except IndependentRuntimeError:
            continue
        raise AssertionError('accepted unknown or malformed public settings')
    assert deck['field']['provider'] == 'LevelImposter' and deck['field']['mode'] == 'Quiz'
    assert deck['field']['cue']['goals'][1]['answer'] == 'five' and deck['tasks'][0]['map'] == 2
    assert 'floor' not in deck['walk'] and 'grid' not in deck['walk']
    print('PASS map, quiz and station view round trip without private navigation buffers')
    assert idle['camera'] is None and idle['monitors'] is None
    assert here['camera']['reachable'] and here['monitors'] is None
    assert active['camera']['room'] == 11 and len(active['monitors']) == 4
    assert active['monitors'][0]['suits'] == [4] and active['monitors'][1]['bodies'] == [1]
    def refuse(change):
        item = json.loads(samples[-1])
        change(item, item['instruments'])
        try:
            consume(json.dumps(item).encode())
        except IndependentRuntimeError:
            return
        raise AssertionError('accepted an invalid personal view')
    for change in [
        lambda v,p: v.update(dead=True), lambda v,p: v.update(in_vent=True),
        lambda v,p: v.update(meeting={}), lambda v,p: v.update(alarms=[dict(system=14)]),
        lambda v,p: v.update(activity=None), lambda v,p: v['activity'].update(moving=True),
        lambda v,p: p['camera'].update(reachable=False), lambda v,p: p.update(camera=None),
        lambda v,p: p.update(other_actors=[]), lambda v,p: p['monitors'][0].update(player=1),
        lambda v,p: p['monitors'][1].update(corridor='Admin corridor'),
        lambda v,p: p['monitors'][1].update(bodies=[True]), lambda v,p: p['monitors'].pop(),
        lambda v,p: p['monitors'][1].update(suits=[18]), lambda v,p: v.update(p),
    ]:
        refuse(change)
    print('PASS synthetic C# to Python views, idle, available, displayed, malformed and hidden fields')


if __name__ == '__main__':
    if len(sys.argv) == 3 and sys.argv[1] == '--views':
        views(Path(sys.argv[2]).resolve(strict=True))
    else:
        controls()
        completed_choices()
        asyncio.run(main(Path(sys.argv[1]).resolve(strict=True)))
