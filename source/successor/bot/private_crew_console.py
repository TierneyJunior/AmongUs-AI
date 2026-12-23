"""Development console for an already running, explicitly assisted private VM lobby."""
from __future__ import annotations

import argparse
import asyncio
import hashlib
import json
from pathlib import Path
from queue import Empty, Queue
import shutil
import sys
from threading import Event, Thread
from time import monotonic
from uuid import uuid4

if __name__ == '__main__':
    sys.path.insert(0, str(Path(__file__).resolve().parent))
from independent_runtime import IndependentRuntimeConfig, IndependentRuntimeError, IndependentRuntimeSession
from private_crew import PrivateCrew


def read_commands(commands: Queue, stop: Event) -> None:
    while not stop.is_set():
        line = sys.stdin.readline(128)
        if not line or line.strip().lower() in ('stop', 'quit', 'exit'):
            stop.set()
            return
        if len(line) >= 128:
            stop.set()
            return
        if commands.full():
            print('Command pending. Wait for it to finish.', flush=True)
        else:
            commands.put(line.lower().split())


async def operate(session, commands, stop, event):
    crew = PrivateCrew(session, event)
    print('Commands | status | add N | remove guest-001 | route SLOT/all | pause SLOT/all | stop', flush=True)
    expires = monotonic() + 3600
    while not stop.is_set() and monotonic() < expires:
        if not session.runtime_started:
            raise IndependentRuntimeError('runtime-unavailable')
        try:
            command = commands.get_nowait()
        except Empty:
            await crew.tick()
            await asyncio.sleep(.025)
            continue
        if command == ['status']:
            print(await session.lobby())
            for slot in crew.owned:
                snap = session.snapshots.get(slot)
                print(slot, snap.state if snap else 'pending', 'routing' if slot in crew.journeys else 'idle')
        elif len(command) == 2 and command[0] == 'add' and command[1].isascii() and command[1].isdecimal():
            count = int(command[1])
            if not 1 <= count <= 14:
                print('Choose 1 to 14 bots.')
                continue
            confirmed = await crew.add(count, stop.is_set)
            print(f'Host confirmed {confirmed} of {count}. Shortfall {count - confirmed}.')
        elif len(command) == 2 and command[0] == 'remove':
            drained = await crew.remove(command[1])
            print('Client stopped. Check status for host occupancy.' if drained else 'Removal unavailable.')
        elif len(command) == 2 and command[0] in ('pause', 'route'):
            for slot in tuple(crew.owned) if command[1] == 'all' else [command[1]]:
                if command[0] == 'pause':
                    crew.pause(slot)
                elif not crew.start_route(slot):
                    print('Route unavailable.')
        else:
            print('Unknown command.')
        sys.stdout.flush()


async def main(args):
    build = args.build.resolve(strict=True)
    receipt = json.loads((build / 'candidate.json').read_text(encoding='utf-8-sig'))
    if receipt.get('status') != 'compiled-only':
        raise ValueError('Expected a local candidate receipt')
    dll = build / 'bin' / 'HeadlessRuntimeHost' / 'release' / 'HeadlessRuntimeHost.dll'
    pinned = {entry['name']: entry['sha256'] for entry in receipt['outputs']}
    outputs = {str(path.relative_to(build)): hashlib.sha256(path.read_bytes()).hexdigest().upper()
               for path in dll.parent.iterdir() if path.is_file()}
    if (not dll.is_file() or outputs != {name: sha for name, sha in pinned.items()
                                       if (build / name).parent == dll.parent}):
        raise ValueError('Candidate contents changed')
    cfg = IndependentRuntimeConfig(Path(shutil.which('dotnet')), dll, args.run_id, '127.0.0.1',
        22023, (), args.limit, True, args.confirm_private_local, request_timeout=5,
        shutdown_timeout=10, private_host_pid=args.pid)
    session = IndependentRuntimeSession(cfg)
    folder = build / 'runs' / uuid4().hex
    folder.mkdir(parents=True)
    print('Local checkpoint', folder)
    commands, stop = Queue(maxsize=1), Event()
    began = monotonic()
    with (folder / 'events.jsonl').open('x', encoding='utf-8') as log:
        def event(slot: str, code: str):
            if log.tell() < 2_000_000:
                log.write(json.dumps(dict(ms=int(1000 * (monotonic() - began)), slot=slot, event=code)) + '\n')
                log.flush()
            if code != 'step_attempted':
                print(slot, code, flush=True)
        try:
            await session.start()
            Thread(target=read_commands, args=(commands, stop), daemon=True).start()
            await operate(session, commands, stop, event)
        finally:
            stop.set()
            cleanup = await session.close()
            summary = dict(source_drain=cleanup.source_drain_confirmed, exited=cleanup.process_exited,
                forced=cleanup.forced_termination, failure=session.failure, live_match_verified=False)
            (folder / 'cleanup.json').write_text(json.dumps(summary, indent=2), encoding='utf-8')
            print(summary)
    return 0 if cleanup.source_drain_confirmed else 1


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--build', type=Path, required=True)
    parser.add_argument('--pid', type=int, required=True)
    parser.add_argument('--run-id', required=True)
    parser.add_argument('--limit', type=int, choices=range(1, 15), default=14)
    parser.add_argument('--confirm-private-local', action='store_true', required=True)
    raise SystemExit(asyncio.run(main(parser.parse_args())))
