"""Verify staged developer builds and record bounded offline checks. No gameplay launch."""
import argparse
from datetime import datetime, timezone
import hashlib
import json
from pathlib import Path
import subprocess
import sys
from time import monotonic
from uuid import uuid4


HERE = Path(__file__).resolve().parent
SOURCE = HERE.parents[1]


def digest(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest().upper()


def verify(build, archive):
    manifest = build / 'candidate.json'
    data = json.loads(manifest.read_text(encoding='utf-8-sig'))
    if data.get('status') != 'compiled-only':
        raise ValueError('Missing local candidate manifest')
    target = build / 'bin' / 'HeadlessRuntimeHost' / 'release' / 'HeadlessRuntimeHost.dll'
    helper = build / 'helper' / 'EHRAI.PrivateHost.dll'
    if digest(helper) != data['helper']:
        raise ValueError('Host helper differs from build')
    for collection, root in [('inputs', SOURCE), ('outputs', build)]:
        for item in data[collection]:
            path = (root / item['name']).resolve(strict=True)
            if not path.is_relative_to(root) or digest(path) != item['sha256']:
                raise ValueError(f"Build mismatch {item['name']}")
    outputs = {build / e['name'] for e in data['outputs']}
    if target not in outputs or outputs != {p for p in (build / 'bin').rglob('*') if p.is_file()}:
        raise ValueError('Unexpected binary inventory')
    checks = build / 'checks' / uuid4().hex
    checks.mkdir(parents=True)
    report = dict(status='running', started=datetime.now(timezone.utc).isoformat(),
                  baseCommit=data['baseCommit'], manifest=digest(manifest), helper=digest(helper),
                  runtime=digest(target), gameLaunched=False, liveMatchVerified=False,
                  publicReleaseAdmitted=False, checks=[])
    print(checks, flush=True)

    def save():
        pending = checks / 'receipt.tmp'
        pending.write_text(json.dumps(report, indent=2), encoding='utf-8')
        pending.replace(checks / 'receipt.json')

    save()
    python = [sys.executable, '-I', '-S', '-B']
    jobs = [
        ('players', python + [HERE / 'check_private_players.py'], 20),
        ('maps', python + [HERE / 'check_maps.py'], 20),
        ('speech', python + [HERE / 'check_private_language.py'], 20),
        ('destinations', python + [HERE / 'check_destinations.py'], 20),
        ('inventory', python + [HERE.parent / 'classic_assignment.py', archive], 30),
        ('source', python + [HERE.parent / 'headless_runtime_host' / 'test_source_safety.py'], 20),
        ('routes', python + [HERE / 'check_routes.py'], 15),
        ('synthetic-room', python + [HERE / 'check_private_room.py', target], 40),
        ('runtime', ['dotnet', target, '--self-test'], 90),
        ('personal-view', python + [HERE / 'check_private_room.py', '--views', checks / 'runtime.log'], 10),
    ]
    for name, command, timeout in jobs:
        start = monotonic()
        path = checks / (name + '.log')
        with path.open('xb') as output:
            try:
                result = subprocess.run(command, timeout=timeout, cwd=SOURCE.parent,
                    stdin=subprocess.DEVNULL, stdout=output, stderr=subprocess.STDOUT, check=False)
                outcome = 'passed' if result.returncode == 0 else 'failed'
            except subprocess.TimeoutExpired:
                outcome = 'timeout'
            except OSError:
                outcome = 'launch_failed'
        if outcome == 'passed' and name == 'runtime' and b'PASS assisted Local synthetic' not in path.read_bytes():
            outcome = 'assisted_test_missing'
        report['checks'].append(dict(name=name, outcome=outcome, log=path.name, sha256=digest(path),
                                     seconds=round(monotonic() - start, 3)))
        print(name, outcome, flush=True)
        if outcome != 'passed':
            report['status'] = 'stopped'
            save()
            return 1
        save()
    report['status'] = 'offline_checks_passed'
    save()
    return 0


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('build', type=Path)
    parser.add_argument('archive', type=Path)
    args = parser.parse_args()
    raise SystemExit(verify(args.build.resolve(strict=True), args.archive.resolve(strict=True)))
