"""Read-only, privacy-safe setup checks. Never sends a gameplay/model action."""
from __future__ import annotations

import argparse
from dataclasses import dataclass
import http.client
import io
import json
import math
import re
import socket
import time
from typing import Callable
from urllib.parse import urlsplit

from bridge_compatibility import SOURCE_BRIDGE_VERSION, require_bridge
from execution_freshness import read_fresh_state
from runtime_compatibility import GAME_VERSIONS, runtime_diagnostic, supported_environment

MAX_RESPONSE_BYTES = 1024 * 1024
DEFAULT_TIMEOUT = 3.0
FEATURES = {
    'socialDecisionGuardVersion': 1,
    'meetingRoleGuardVersion': 1, 'repairActionGuardVersion': 1, 'gameLifecycleVersion': 1, 'reportActionGuardVersion': 2, 'hudActionGuardVersion': 1, 'fairWorldTelemetryVersion': 1, 'taskActionGuardVersion': 1, 'telemetryVersion': 1, 'taskTelemetryVersion': 1, 'taskTargetTelemetryVersion': 1,
    'meetingTelemetryVersion': 2, 'roleTelemetryVersion': 3, 'chatTelemetryVersion': 2,
    'sabotageTelemetryVersion': 1, 'movementLeaseVersion': 1, 'runtimeTelemetryVersion': 1,
}
# The task postfix upgrades the base enhanced schema from 1 to 2. Both
# concrete layered formats are reviewed; future values still fail closed.
FEATURE_SCHEMAS = {key: frozenset({version}) for key, version in FEATURES.items()}
FEATURE_SCHEMAS["telemetryVersion"] = frozenset({1, 2})
LOOPBACK_HOSTS = frozenset({'127.0.0.1', 'localhost', '::1'})
HINTS = {
    'reasoning-configuration-invalid': 'Choose an explicit bounded reasoning JSON file; review every profile, installed inventory and resource budget locally.',
    'reasoning-mode-conflict': 'Choose --no-qwen or --reasoning-config, never both.',
    'reasoning-disabled': 'The reasoning file is disabled. Enable it only after reviewing local models and budgets, or run the session with --no-qwen.',
    'configuration-invalid': 'Check controller host/port and OLLAMA_MODEL/TIMEOUT/NUM_CTX/NUM_PREDICT settings; use one matching checkout.',
    'bridge-unreachable': 'Start the intended game with the matching bridge; stop other controllers before this check.',
    'bridge-timeout': 'Stop other controllers: the bridge serves one state connection at a time. Relaunch if telemetry is stuck.',
    'bridge-malformed': 'Use a matching bridge/Python checkout and rebuild; the state response was incomplete or malformed.',
    'bridge-too-large': 'State response exceeded the diagnostic limit; inspect the bridge version without sharing raw state.',
    'bridge-unsupported': 'Close the game, rebuild the matching bridge and deliberately install it before relaunching.',
    'player-not-ready': 'Enter a private lobby or stock-map game so the local player exists, then rerun.',
    'state-stale': 'The snapshot is stale or the clock changed; relaunch and check the local clock.',
    'state-not-advancing': 'The bridge cache is not advancing. Stop other controllers and check the game is responding.',
    'session-changed': 'The game/bridge restarted during the check. Rerun against one stable session.',
    'freshness-missing': 'Freshness metadata is missing or malformed; rebuild and relaunch the matching bridge.',
    'features-missing': 'Some required telemetry schemas are missing or unsupported. Rebuild/relaunch and retry after the player is ready.',
    'runtime-unavailable': 'Runtime metadata is unavailable; use the current bridge and obtain a fresh player snapshot.',
    'runtime-mismatch': 'Use stock-map Among Us 19 / EHR 8.0.3 IL2CPP x64 with the full EHR runtime package; LevelImposter is not required.',
    'artifact-unavailable': 'Build locally with: dotnet build bridge/EHR-AIBridge.csproj --configuration Release -p:AmongUsPath=',
    'artifact-source-mismatch': 'The source version does not match this Python checkout. Preserve local edits and reconcile the checkout.',
    'artifact-older-than-source': 'The Release artifact predates source changes; rebuild without deployment, then deliberately install with the game closed.',
    'ollama-unreachable': 'Start local Ollama and verify the controller endpoint; this check does not start or install it.',
    'ollama-timeout': 'Local Ollama did not finish responding within the diagnostic deadline.',
    'ollama-too-large': 'The local model-list response exceeded the diagnostic limit.',
    'ollama-malformed': 'Ollama returned an invalid or truncated model-list response.',
    'ollama-http-error': 'The local model-list endpoint returned a non-success status.',
    'ollama-redirect': 'Redirects are refused. Configure the controller to use the local Ollama endpoint directly.',
    'model-identity-mismatch': 'The listed Qwen model differs from the reviewed local version. Check its digest, size and storage before starting.',
    'model-not-listed': 'Check OLLAMA_MODEL against your locally installed models; this tool never pulls or generates a model.',
    'offline-skipped': 'Offline mode cannot verify the running bridge or Ollama and cannot report setup checks passed.',
}


class ProbeFailure(RuntimeError):
    def __init__(self, code: str):
        self.code = code
        super().__init__(code)


class ModelIdentityMismatch(ProbeFailure):
    def __init__(self):
        super().__init__('model-identity-mismatch')


@dataclass(frozen=True)
class Configuration:
    host: str
    port: int
    ollama_host: str
    ollama_port: int
    model: str | None


def _model_name(value: object) -> str | None:
    if not isinstance(value, str) or not re.fullmatch(r'[A-Za-z0-9][A-Za-z0-9._:/-]{0,127}', value):
        return None
    return value if ':' in value.rsplit('/', 1)[-1] else value + ':latest'


def load_configuration() -> Configuration:
    try:
        import crew_ai
        import main
        import meeting_ai
        import ollama_client
        endpoints = [(crew_ai.HOST, crew_ai.PORT), (main.HOST, main.PORT),
                     (meeting_ai.HOST, meeting_ai.BRIDGE_PORT)]
        host, port = endpoints[0]
        parsed = urlsplit(ollama_client.BASE_URL)
        if (any(endpoint != (host, port) for endpoint in endpoints)
                or host not in LOOPBACK_HOSTS or type(port) is not int or not 1 <= port <= 65535
                or parsed.scheme != 'http' or parsed.hostname not in LOOPBACK_HOSTS
                or parsed.username is not None or parsed.password is not None
                or parsed.path != '/api/chat' or parsed.query or parsed.fragment
                or _model_name(ollama_client.MODEL) is None
                or not math.isfinite(ollama_client.REQUEST_TIMEOUT) or ollama_client.REQUEST_TIMEOUT <= 0
                or ollama_client.CONTEXT_LENGTH <= 0 or ollama_client.MAX_OUTPUT_TOKENS <= 0):
            raise ValueError()
        ollama_port = parsed.port or 80
        if not 1 <= ollama_port <= 65535:
            raise ValueError()
        return Configuration(host, port, parsed.hostname, ollama_port, ollama_client.MODEL)
    except (ValueError, TypeError, AttributeError, ImportError, OverflowError):
        raise ProbeFailure('configuration-invalid') from None


def validate_configuration(config: Configuration, *, require_model: bool = True) -> None:
    if (not isinstance(config.host, str) or not isinstance(config.ollama_host, str)
            or config.host not in LOOPBACK_HOSTS or config.ollama_host not in LOOPBACK_HOSTS
            or type(config.port) is not int or not 1 <= config.port <= 65535
            or type(config.ollama_port) is not int or not 1 <= config.ollama_port <= 65535
            or require_model and _model_name(config.model) is None):
        raise ProbeFailure('configuration-invalid')


def _remaining(deadline: float) -> float:
    remaining = deadline - time.monotonic()
    if remaining <= 0:
        raise TimeoutError()
    return remaining


class StateReader:
    def __init__(self, sock: socket.socket, deadline: float):
        self.sock, self.deadline, self.buffer = sock, deadline, b''

    def __call__(self) -> dict:
        self.sock.settimeout(_remaining(self.deadline))
        self.sock.sendall(b'state\n')
        while b'\n' not in self.buffer:
            if len(self.buffer) >= MAX_RESPONSE_BYTES:
                raise ProbeFailure('bridge-too-large')
            self.sock.settimeout(_remaining(self.deadline))
            chunk = self.sock.recv(min(65536, MAX_RESPONSE_BYTES + 1 - len(self.buffer)))
            if not chunk:
                raise ProbeFailure('bridge-malformed')
            self.buffer += chunk
        line, self.buffer = self.buffer.split(b'\n', 1)
        if len(line) > MAX_RESPONSE_BYTES:
            raise ProbeFailure('bridge-too-large')
        try:
            state = json.loads(line.decode('utf-8'))
        except (UnicodeError, ValueError, RecursionError):
            raise ProbeFailure('bridge-malformed') from None
        if not isinstance(state, dict) or not isinstance(state.get('bridge'), dict):
            raise ProbeFailure('bridge-malformed')
        if state.get('ready') is True:
            player = state.get('self')
            if (not isinstance(player, dict) or type(player.get('id')) is not int
                    or not 0 <= player['id'] <= 255):
                raise ProbeFailure('bridge-malformed')
        return state


def probe_bridge(config: Configuration, timeout: float) -> tuple[dict, bool, str | None]:
    validate_configuration(config, require_model=False)
    deadline = time.monotonic() + timeout
    try:
        with socket.create_connection((config.host, config.port), timeout=_remaining(deadline)) as sock:
            reader = StateReader(sock, deadline)
            original = reader()
            try:
                require_bridge(original, 'guarded_freshness')
            except RuntimeError:
                return original, False, 'bridge-unsupported'
            if original.get('ready') is not True:
                return original, False, 'player-not-ready'
            try:
                return read_fresh_state(original, reader), True, None
            except ProbeFailure:
                raise
            except RuntimeError as exc:
                # Map our existing helper's fixed failures, never print its input/error.
                message = str(exc)
                if 'session changed' in message:
                    code = 'session-changed'
                elif 'did not advance' in message:
                    code = 'state-not-advancing'
                elif 'stale or its clock' in message:
                    code = 'state-stale'
                elif 'not ready' in message:
                    code = 'player-not-ready'
                elif 'Unsupported bridge' in message:
                    code = 'bridge-unsupported'
                else:
                    code = 'freshness-missing'
                return original, False, code
    except TimeoutError:
        raise ProbeFailure('bridge-timeout') from None
    except OSError:
        raise ProbeFailure('bridge-unreachable') from None


class _MemorySocket(io.BytesIO):
    """HTTPResponse closes its file when it reaches the advertised length."""

    def makefile(self, *_args, **_kwargs):
        return self

    def close(self):
        if not self.closed:
            self.consumed = self.tell()
        super().close()


def parse_model_inventory_response(raw: bytes, *, required=()) -> frozenset[str]:
    from local_model_setup import MODELS, reviewed_inventory_row, strict_json
    if len(raw) > MAX_RESPONSE_BYTES:
        raise ProbeFailure('ollama-too-large')
    try:
        with _MemorySocket(raw) as stream, http.client.HTTPResponse(stream) as response:
            response.begin()
            if 300 <= response.status < 400:
                raise ProbeFailure('ollama-redirect')
            if response.status != 200:
                raise ProbeFailure('ollama-http-error')
            lengths = response.headers.get_all('Content-Length', [])
            encodings = response.headers.get_all('Transfer-Encoding', [])
            if (response.headers.defects or response.getheader('Content-Encoding')
                    or (encodings and (lengths or not response.chunked or len(encodings) != 1))
                    or (lengths and (len(lengths) != 1 or not re.fullmatch('[0-9]+', lengths[0])))):
                raise ValueError()
            body = response.read(MAX_RESPONSE_BYTES + 1)
            if ((lengths and len(body) != int(lengths[0]))
                    or (stream.consumed if stream.closed else stream.tell()) != len(raw)):
                raise ValueError()
        payload = strict_json(body.decode('utf-8'))
        models = payload.get('models') if isinstance(payload, dict) else None
        if not isinstance(models, list) or len(models) > 128:
            raise ValueError()
        names = set()
        seen = set()
        for item in models:
            if not isinstance(item, dict):
                raise ValueError()
            name = item.get('name', item.get('model'))
            normalized = _model_name(name)
            if normalized is None or normalized in seen:
                raise ValueError()
            seen.add(normalized)
            if ('model' in item and _model_name(item['model']) != normalized):
                raise ValueError()
            # A changed, unselected tag must not prevent another local profile
            # from starting. Never pass that tag to the scheduler as installed.
            if normalized in MODELS and not reviewed_inventory_row(normalized, item):
                if normalized in required:
                    raise ModelIdentityMismatch()
                continue
            # A local endpoint can list cloud-backed models. Never admit them.
            if ('cloud' not in normalized.lower() and item.get('remote_model', '') == ''
                    and item.get('remote_host', '') == ''):
                names.add(normalized)
        return frozenset(names)
    except ProbeFailure:
        raise
    except (ValueError, UnicodeError, http.client.HTTPException, OSError, OverflowError, RecursionError):
        raise ProbeFailure('ollama-malformed') from None


def parse_model_response(raw: bytes, model: str) -> bool:
    if _model_name(model) is None:
        raise ProbeFailure('configuration-invalid')
    return _model_name(model) in parse_model_inventory_response(raw, required={_model_name(model)})


def probe_ollama(config: Configuration, timeout: float) -> bool:
    return _model_name(config.model) in probe_model_inventory(config, timeout)


def probe_model_inventory(config: Configuration, timeout: float, *, required=None) -> frozenset[str]:
    validate_configuration(config)
    deadline = time.monotonic() + timeout
    host_header = f'[{config.ollama_host}]' if ':' in config.ollama_host else config.ollama_host
    request = (f'GET /api/tags HTTP/1.1\r\nHost: {host_header}:{config.ollama_port}\r\n'
               'Accept: application/json\r\nAccept-Encoding: identity\r\nConnection: close\r\n\r\n').encode('ascii')
    try:
        # Direct loopback socket: no proxy environment, redirect, POST, pull or inference.
        with socket.create_connection((config.ollama_host, config.ollama_port), timeout=_remaining(deadline)) as sock:
            sock.settimeout(_remaining(deadline))
            sock.sendall(request)
            chunks, count = [], 0
            while True:
                sock.settimeout(_remaining(deadline))
                chunk = sock.recv(min(65536, MAX_RESPONSE_BYTES + 1 - count))
                if not chunk:
                    break
                chunks.append(chunk)
                count += len(chunk)
                if count > MAX_RESPONSE_BYTES:
                    raise ProbeFailure('ollama-too-large')
            _remaining(deadline)
            inventory = parse_model_inventory_response(b''.join(chunks),
                required={_model_name(config.model)} if required is None else required)
            _remaining(deadline)
            return inventory
    except TimeoutError:
        raise ProbeFailure('ollama-timeout') from None
    except OSError:
        raise ProbeFailure('ollama-unreachable') from None


def _check(name: str, passed: bool, code: str, details: dict | None = None) -> dict:
    return {'check': name, 'status': 'pass' if passed else 'fail', 'code': code,
            'hint': '' if passed else HINTS.get(code, 'Recheck the matching local setup.'),
            'details': details or {}}


def _version(value: object) -> str | None:
    return value if isinstance(value, str) and len(value) <= 128 and re.fullmatch(r'[0-9]+\.[0-9]+\.[0-9]+(?:\.[0-9]+)?(?:[-+][0-9A-Za-z._+-]{1,96})?', value) else None


def evaluate_bridge(state: dict, fresh: bool, failure: str | None) -> list[dict]:
    bridge = state.get('bridge') if isinstance(state.get('bridge'), dict) else {}
    checks = [_check('bridge_snapshot', fresh, failure or 'fresh-snapshot',
                     {'reportedVersion': _version(bridge.get('version')), 'playerReady': state.get('ready') is True})]
    missing = [key for key, versions in FEATURE_SCHEMAS.items()
               if type(bridge.get(key)) is not int or bridge[key] not in versions]
    checks.append(_check('feature_schemas', fresh and not missing, 'features-present' if fresh and not missing else 'features-missing',
                         {'unverifiedFeatures': missing if fresh else list(FEATURES)}))
    diagnostic = runtime_diagnostic(state)
    matches = fresh and diagnostic['supported']
    checks.append(_check('observed_runtime', matches, 'target-metadata-matches' if matches else
                         (diagnostic['code'] if fresh else 'runtime-unavailable'),
                         {**diagnostic['observed'], 'supportedEnvironment': diagnostic['supportedEnvironment']}))
    return checks


def deputy_admission_diagnostic(state: object, fresh: bool = False) -> dict:
    """Fixed allowlist only. A local gate pass is not whole-action readiness."""
    result = {'version': 1, 'snapshotFresh': fresh is True,
              'meaning': 'cached-local-gate-only-not-action-readiness'}
    raw = state.get('deputyAdmissionDiagnostics') if type(state) is dict else None
    valid_root = (fresh is True and type(raw) is dict
                  and type(raw.get('version')) is int and raw['version'] == 1)
    statuses = {'not-sampled', 'unavailable', 'admitted', 'rejected', 'lost'}
    failures = {'capture-rejected', 'evaluation-failed', 'retained-check-failed', 'admission-lost'}
    for name in ('sourceProof', 'schedulerCertificate'):
        value = raw.get(name) if valid_root else None
        status = value.get('status') if type(value) is dict else None
        failure = value.get('firstFailure') if type(value) is dict else None
        coherent = (type(status) is str and status in statuses and type(failure) is str
                    and (failure in failures if status in {'rejected', 'lost'} else failure == 'none'))
        result[name] = {'status': status if coherent else 'unknown',
                        'firstFailure': failure if coherent else 'unknown'}
    return result


def artifact_report() -> dict:
    from bridge_artifact import BRIDGE_SOURCE_PATH, BRIDGE_RELEASE_PATH, bridge_build_report
    if BRIDGE_RELEASE_PATH.exists() and BRIDGE_RELEASE_PATH.stat().st_size > 32 * 1024 * 1024:
        raise ValueError('unexpected artifact size')
    report = bridge_build_report()
    try:
        sources = list(BRIDGE_SOURCE_PATH.parent.glob('*.cs')) + list(BRIDGE_SOURCE_PATH.parent.glob('*.csproj'))
        report['sourceModified'] = max(path.stat().st_mtime for path in sources)
    except OSError:
        report['sourceModified'] = None
    return report


def evaluate_artifact(report: dict) -> dict:
    source_version = _version(report.get('sourceVersion'))
    size, digest = report.get('artifactSize'), report.get('artifactSha256')
    valid = (report.get('artifactExists') is True and type(size) is int and size > 0
             and isinstance(digest, str) and re.fullmatch(r'[0-9a-f]{64}', digest) is not None
             and not report.get('issues'))
    code = 'artifact-metadata-present' if valid else 'artifact-unavailable'
    if source_version != SOURCE_BRIDGE_VERSION:
        valid, code = False, 'artifact-source-mismatch'
    modified, source_modified = report.get('artifactModified'), report.get('sourceModified')
    if valid:
        if any(type(value) not in (float, int) or not math.isfinite(value) or value < 0
               for value in (modified, source_modified)):
            valid, code = False, 'artifact-unavailable'
        elif modified < source_modified:
            valid, code = False, 'artifact-older-than-source'
    return _check('local_artifact', valid, code,
                  {'sourceVersion': source_version, 'artifactExists': report.get('artifactExists') is True,
                   'artifactSize': size if type(size) is int and size >= 0 else None,
                   'artifactSha256': digest if isinstance(digest, str) and re.fullmatch(r'[0-9a-f]{64}', digest) else None,
                   'embeddedDllVersionVerified': False, 'deploymentVerified': False})


def run_preflight(*, timeout: float = DEFAULT_TIMEOUT, offline: bool = False, reasoning_config=None,
                  no_qwen: bool = False) -> dict:
    result = {'schemaVersion': 1, 'checksPassed': False, 'exitCode': 1, 'checks': [],
              'deputyAdmissionDiagnostics': deputy_admission_diagnostic(None),
              'supportedEnvironment': supported_environment(),
              'limits': ['No gameplay actions or model inference were requested.',
                         'Matching metadata does not verify custom interop, deployment, inference, or live gameplay.',
                         'Current target excludes LevelImposter.',
                         'No PC IP, telemetry upload, hardware benchmark or capacity claim is required.']}
    if type(no_qwen) is not bool or no_qwen and reasoning_config is not None:
        result['checks'] = [_check('reasoning_configuration', False, 'reasoning-mode-conflict')]
        result['exitCode'] = 2
        return result
    reasoning = None
    if no_qwen:
        result['checks'].append({'check': 'ollama_model', 'status': 'not-requested',
            'code': 'reasoning-not-requested', 'hint': '',
            'details': {'reasoningRequested': False, 'inventoryMeasured': False,
                        'inferenceTested': False, 'hardwareCapacityVerified': False}})
    if reasoning_config is not None:
        try:
            from reasoning_configuration import load_configuration as load_reasoning
            reasoning = load_reasoning(reasoning_config)
        except (OSError, ValueError, TypeError):
            result['checks'] = [_check('reasoning_configuration', False, 'reasoning-configuration-invalid')]
            result['exitCode'] = 2
            return result
    try:
        if no_qwen:
            # Fixed production loopback contract, with no invented model profile
            # and no import/validation of unrelated legacy OLLAMA_* settings.
            config = Configuration('127.0.0.1', 47777, '127.0.0.1', 11434, None)
        else:
            config = (load_configuration() if reasoning is None else Configuration(
                '127.0.0.1', 47777, '127.0.0.1', 11434,
                reasoning.profiles[0].name if reasoning.profiles else 'unconfigured:local'))
    except ProbeFailure as exc:
        result['checks'] = [_check('configuration', False, exc.code)]
        result['exitCode'] = 2
        return result
    if reasoning is not None:
        result['checks'].append(_check('reasoning_configuration', reasoning.limits.enabled,
            'reasoning-configured' if reasoning.limits.enabled else 'reasoning-disabled', reasoning.report()))
    try:
        result['checks'].append(evaluate_artifact(artifact_report()))
    except (OSError, ValueError, TypeError):
        result['checks'].append(_check('local_artifact', False, 'artifact-unavailable'))
    if offline:
        result['checks'].append(_check('running_services', False, 'offline-skipped'))
        return result
    try:
        state, fresh, failure = probe_bridge(config, timeout)
        result['checks'].extend(evaluate_bridge(state, fresh, failure))
        result['deputyAdmissionDiagnostics'] = deputy_admission_diagnostic(state, fresh)
    except ProbeFailure as exc:
        result['checks'].append(_check('bridge_snapshot', False, exc.code))
    if not no_qwen:
        try:
            if reasoning is None:
                found = probe_ollama(config, timeout)
                details = {'configuredModelListed': found, 'inferenceTested': False}
            elif not reasoning.limits.enabled:
                found = False
                details = {'inventoryMeasured': False, 'inferenceTested': False}
            else:
                required = {profile.name for profile in reasoning.eligible_profiles}
                inventory = probe_model_inventory(config, timeout, required=required)
                found = bool(required) and required <= inventory
                details = {'configuredEligibleModelsListed': found, 'inventorySource': 'local-daemon-reported',
                           'inventoryMeasured': True, 'hardwareCapacityVerified': False, 'inferenceTested': False}
            result['checks'].append(_check('ollama_model', found, 'model-listed' if found else 'model-not-listed', details))
        except ProbeFailure as exc:
            result['checks'].append(_check('ollama_model', False, exc.code))
    result['checksPassed'] = all(item['status'] in ('pass', 'not-requested') for item in result['checks'])
    result['exitCode'] = 0 if result['checksPassed'] else 1
    return result


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description='Read-only local setup preflight; stop other controllers first.')
    parser.add_argument('--json', action='store_true', help='print only a privacy-safe JSON report')
    reasoning_mode = parser.add_mutually_exclusive_group()
    reasoning_mode.add_argument('--reasoning-config', metavar='PATH', help='explicit local model profiles/inventory/budgets; offline loading never contacts a service')
    reasoning_mode.add_argument('--no-qwen', action='store_true', help='check deterministic setup only; do not import model settings or contact Ollama')
    parser.add_argument('--offline', action='store_true', help='check local artifact only; never reports complete readiness')
    parser.add_argument('--timeout', type=float, default=DEFAULT_TIMEOUT, help='total seconds per network probe, 0.1 to 10')
    args = parser.parse_args(argv)
    if not math.isfinite(args.timeout) or not 0.1 <= args.timeout <= 10:
        result = {'schemaVersion': 1, 'checksPassed': False, 'exitCode': 2,
                  'checks': [_check('configuration', False, 'configuration-invalid')], 'limits': []}
    else:
        result = run_preflight(timeout=args.timeout, offline=args.offline, reasoning_config=args.reasoning_config,
                               no_qwen=args.no_qwen)
    if args.json:
        print(json.dumps(result, indent=2, sort_keys=True))
    else:
        print('Preflight checks passed; live validation remains pending.' if result['checksPassed'] else 'Preflight checks are incomplete; no actions were sent.')
        for item in result['checks']:
            print(f"  {item['status'].upper()} {item['check']}: {item['code']}")
            if item['hint']:
                print(f"    {item['hint']}")
        for limit in result['limits']:
            print(f'  {limit}')
    return result['exitCode']


if __name__ == '__main__':
    raise SystemExit(main())
