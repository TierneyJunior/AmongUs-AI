"""Explicit, experimental v2 participant process owner. Importing performs no I/O.

This is not a local-HUD Session, gameplay bridge, replay runner or model client.
Startup and Ready-attempt receipts are not successful native compatibility proof.
"""
from __future__ import annotations

import asyncio
from dataclasses import dataclass, field, replace
import ipaddress
import json
import math
import os
import struct
from pathlib import Path
import re
from typing import Any
from uuid import UUID, uuid4

MAX_FRAME = 65535
MAX_DEPTH = 8
MAX_FIELDS = 24
PERSONAL_VIEW_VERSION = 3
MAX_INTEGER = (1 << 63) - 1
_LABEL = re.compile(r'[A-Za-z0-9_-]{1,32}\Z')
_REASON = re.compile(r'[A-Za-z0-9_-]{1,96}\Z')
_STATES = frozenset({'connecting', 'transport_connected', 'joined', 'lobby_waiting',
                     'ready_attempt_returned', 'subject_bound', 'awaiting_bootstrap',
                     'ended', 'returning', 'waiting_for_host', 'unavailable', 'terminal'})
_MISSING_MOVEMENT_PREDICATES = frozenset({'own_control_binding', 'original_bootstrap',
    'native_initialization', 'ordinary_mobility', 'physics_speed',
    'collision_geometry', 'fresh_motion', 'meeting_inactive', 'vent_inactive'})
_UNPROVEN_MOVEMENT_PREDICATES = frozenset({'native_initialization',
    'ordinary_mobility', 'physics_speed', 'collision_geometry',
    'meeting_inactive', 'vent_inactive'})
_MOVEMENT_REASONS = {
    'refused': frozenset({'movement_permission_unavailable', 'invalid_input',
                         'runtime_unavailable', 'send_failed'}),
    'stale': frozenset({'stale_observation'}),
    'unknown': frozenset({'send_outcome_unknown'}),
    'attempt_returned': frozenset({'attempt_returned'}),
}


class IndependentRuntimeError(RuntimeError):
    """Contains only a fixed local error code, never peer payload or endpoint text."""


def _reject() -> None:
    raise IndependentRuntimeError('invalid-runtime-protocol')


def _integer(value: Any, minimum: int = 0, maximum: int = MAX_INTEGER) -> int:
    if type(value) is not int or not minimum <= value <= maximum:
        _reject()
    return value


def _uuid(value: Any) -> str:
    if type(value) is not str or len(value) != 36:
        _reject()
    try:
        if str(UUID(value)) != value:
            _reject()
    except ValueError:
        _reject()
    return value


def _exact(value: Any, fields: set[str]) -> None:
    if type(value) is not dict or set(value) != fields:
        _reject()


def _unique(pairs: list[tuple[str, Any]]) -> dict[str, Any]:
    if len(pairs) > MAX_FIELDS:
        _reject()
    result: dict[str, Any] = {}
    for key, value in pairs:
        if key in result or len(key) > 64:
            _reject()
        result[key] = value
    return result


def _decode(frame: bytes) -> dict[str, Any]:
    # Check nesting before parsing, including malicious deeply nested short frames.
    depth = 0
    quoted = escaped = False
    for byte in frame:
        if quoted:
            if escaped:
                escaped = False
            elif byte == 92:
                escaped = True
            elif byte == 34:
                quoted = False
        elif byte == 34:
            quoted = True
        elif byte in (91, 123):
            depth += 1
            if depth > MAX_DEPTH:
                _reject()
        elif byte in (93, 125):
            depth -= 1
            if depth < 0:
                _reject()
    try:
        value = json.loads(frame.decode('utf-8'), object_pairs_hook=_unique,
                           parse_constant=lambda _: _reject())
    except (UnicodeError, ValueError, RecursionError):
        _reject()
    if type(value) is not dict:
        _reject()
    return value


def participant_limit(*, capacity: int, occupied: int, reserved: int, budget: int) -> int:
    """Maximum new clients from the operator's snapshot, including the local limit."""
    # ProtocolProfile.MaxClients bounds the decoder, not the native lobby size.
    if (any(type(n) is not int for n in (capacity, occupied, reserved, budget))
            or not 1 <= occupied <= capacity <= 32
            or not 0 <= reserved <= capacity - occupied
            or not 1 <= budget <= 2147483647):
        raise IndependentRuntimeError('invalid-participant-count')
    return min(budget, capacity - occupied - reserved)


def participant_slots(count: int, *, capacity: int, occupied: int, reserved: int,
                      budget: int, labels: str = '') -> tuple[str, ...]:
    """Plan a new group from operator counts. This does not discover or claim seats."""
    limit = participant_limit(capacity=capacity, occupied=occupied, reserved=reserved, budget=budget)
    if type(count) is not int or not 1 <= count <= limit or type(labels) is not str:
        raise IndependentRuntimeError('invalid-participant-count')
    if not labels.strip():
        return tuple(f'participant_{i}' for i in range(1, count + 1))
    slots = tuple(label.strip() for label in labels.split(','))
    if (len(slots) != count or len(set(slots)) != count
            or any(not _LABEL.fullmatch(label) for label in slots)):
        raise IndependentRuntimeError('invalid-participant-labels')
    return slots


@dataclass(frozen=True)
class IndependentRuntimeConfig:
    dotnet_path: Path = field(repr=False)
    dll_path: Path = field(repr=False)
    run_id: str
    address: str = field(repr=False)
    port: int = field(repr=False)
    slots: tuple[str, ...]
    max_participants: int
    enable_experimental: bool = False
    private_test_confirmed: bool = False
    request_timeout: float = 15.0
    shutdown_timeout: float = 15.0
    private_host_pid: int | None = None
    private_match: bool = False

    def validate(self) -> None:
        """All checks precede process creation. Numeric private IPv4 only."""
        try:
            if self.enable_experimental is not True or self.private_test_confirmed is not True:
                _reject()
            _uuid(self.run_id)
            _integer(self.max_participants, 1, 2147483647)
            _integer(self.port, 1, 65535)
            if type(self.slots) is not tuple:
                _reject()
            if type(self.private_match) is not bool or self.private_match and self.private_host_pid is None:
                _reject()
            if self.private_host_pid is not None:
                _integer(self.private_host_pid, 1, 2147483647)
                if (os.name != 'nt' or not UUID(self.run_id).int or self.address != '127.0.0.1'
                        or self.port != 22023 or self.max_participants > 14 or self.slots):
                    _reject()
            elif not 1 <= len(self.slots) <= self.max_participants:
                _reject()
            if any(type(s) is not str or not _LABEL.fullmatch(s) for s in self.slots):
                _reject()
            if len(set(self.slots)) != len(self.slots):
                _reject()
            for duration in (self.request_timeout, self.shutdown_timeout):
                if type(duration) not in (int, float) or not 0.1 <= duration <= 120:
                    _reject()
            if type(self.address) is not str:
                _reject()
            address = ipaddress.IPv4Address(self.address)
            if str(address) != self.address:
                _reject()
            a, b, _, d = address.packed
            private = a == 10 or (a == 172 and 16 <= b <= 31) or (a == 192 and b == 168)
            if self.address != '127.0.0.1' and (not private or d in (0, 255)):
                _reject()
            for path in (self.dotnet_path, self.dll_path):
                if not isinstance(path, Path) or not path.is_absolute() or not path.is_file():
                    _reject()
            if self.dll_path.suffix.lower() != '.dll':
                _reject()
            # Reject the complete start frame before any child/socket can exist.
            start = dict(version=2, type='start', request_id=1, run_id=self.run_id,
                         address=self.address, port=self.port, slots=list(self.slots),
                         max_participants=self.max_participants, private_test_confirmed=True)
            if self.private_host_pid is not None:
                start['private_host_pid'] = self.private_host_pid
            if self.private_match:
                start['private_match'] = True
            if len(json.dumps(start, separators=(',', ':'), allow_nan=False).encode('utf-8')) > MAX_FRAME:
                _reject()
        except (ValueError, OSError, IndependentRuntimeError):
            raise IndependentRuntimeError('invalid-runtime-config') from None


@dataclass(frozen=True)
class OwnSubject:
    player_id: int
    client_id: int
    control_net_id: int
    transform_net_id: int
    info_net_id: int


@dataclass(frozen=True)
class ParticipantSnapshot:
    run_id: str
    sidecar_instance_id: str
    controller_instance_id: str
    slot: str
    state: str
    transport_epoch: int
    session_epoch: int
    round_sequence: int
    joined_observed: bool
    subject_bound: bool
    subject: OwnSubject | None
    ready_attempt_returned: bool
    gameplay_enabled: bool
    live_compatibility_verified: bool
    action_ownership_available: bool
    reason: str | None
    cleanup_completed: bool
    cleanup_faulted: bool


@dataclass(frozen=True)
class OwnMotion:
    sequence: int
    quantized_x: int
    quantized_y: int
    x: float
    y: float
    revision: int
    received_at_ms: int
    sample_age_ms: int
    kind: str


@dataclass(frozen=True)
class OwnGeneralOptions:
    role_id: int
    dead: bool
    death_reason: int
    kill_cooldown: float
    raw_speed: float
    revision: int


@dataclass(frozen=True)
class OwnTaskAssignmentEntry:
    task_id: int
    map_task_index: int


@dataclass(frozen=True)
class OwnTaskAssignment:
    assignment_sequence: int
    delivery_ordinal: int
    entries: tuple[OwnTaskAssignmentEntry, ...]


@dataclass(frozen=True)
class OwnTaskProgressEntry:
    task_id: int
    complete: bool


@dataclass(frozen=True)
class OwnTaskProgress:
    entries: tuple[OwnTaskProgressEntry, ...]


@dataclass(frozen=True)
class OwnVentReceipt:
    kind: str
    vent_id: int
    delivery_ordinal: int
    received_at_ms: int | None


@dataclass(frozen=True)
class OwnLadderReceipt:
    ladder_id: int
    sequence_id: int
    delivery_ordinal: int
    received_at_ms: int | None


@dataclass(frozen=True)
class OwnTraversal:
    """Received events only; neither occupancy nor ordinary mobility is known."""
    revision: int
    in_vent: None
    on_ladder: None
    vent: OwnVentReceipt | None
    ladder: OwnLadderReceipt | None
    observation_only: bool
    ordinary_mobility_available: bool


@dataclass(frozen=True)
class OwnMeetingReceipt:
    """Public lifecycle receipt, never votes, native occupancy, or mobility proof."""
    kind: str
    meeting_net_id: int | None
    revision: int
    received_at_ms: int | None
    in_meeting: None
    observation_only: bool
    ordinary_mobility_available: bool


@dataclass(frozen=True)
class ParticipantObservation:
    run_id: str
    sidecar_instance_id: str
    controller_instance_id: str
    slot: str
    transport_epoch: int
    session_epoch: int
    round_sequence: int
    subject_generation: int
    ship_generation: int
    observation_revision: int
    available: bool
    subject: OwnSubject | None
    motion: OwnMotion | None
    general_options: OwnGeneralOptions | None
    task_assignment: OwnTaskAssignment | None
    task_progress: OwnTaskProgress | None
    traversal: OwnTraversal | None
    meeting: OwnMeetingReceipt | None
    observation_only: bool
    action_ownership_available: bool


@dataclass(frozen=True)
class PrivateLobby:
    available: bool
    capacity: int
    occupied: int
    active: int
    confirmed: int
    addable: int
    authority: str = 'current'


@dataclass(frozen=True)
class TaskMarker:
    x: float
    y: float
    radius: float
    below: bool


@dataclass(frozen=True)
class TaskRoute:
    task_id: int
    map_index: int
    room: str
    points: tuple[tuple[float, float], ...]
    marker: TaskMarker | None = None


def _task_routes(items: Any, assignment: OwnTaskAssignment | None) -> tuple[TaskRoute, ...]:
    if type(items) is not list or len(items) > 30:
        _reject()
    routes = []
    seen = set()
    for item in items:
        if type(item) is not dict or assignment is None:
            _reject()
        _exact(item, {'task_id', 'map_index', 'room', 'points', 'marker'})
        task = _integer(item['task_id'], 0, len(assignment.entries) - 1)
        index = _integer(item['map_index'], 0, 29)
        if task in seen or assignment.entries[task] != OwnTaskAssignmentEntry(task, index):
            _reject()
        seen.add(task)
        if type(item['room']) is not str or not _REASON.fullmatch(item['room']):
            _reject()
        points = item['points']
        if type(points) is not list or not 1 <= len(points) <= 64:
            _reject()
        for point in points:
            if type(point) is not list or len(point) != 2:
                _reject()
            _finite(point[0])
            _finite(point[1])
            if not (-23 < point[0] < 19 and -19 < point[1] < 7):
                _reject()
        marker = item['marker']
        if marker is not None:
            if type(marker) is not dict:
                _reject()
            _exact(marker, {'x', 'y', 'radius', 'below'})
            for key in ('x', 'y', 'radius'):
                _finite(marker[key])
            if (points != [[marker['x'], marker['y']]] or type(marker['below']) is not bool
                    or not .25 <= marker['radius'] <= 3):
                _reject()
            marker = TaskMarker(**marker)
        routes.append(TaskRoute(task, index, item['room'], tuple((x, y) for x, y in points), marker))
    return tuple(routes)


@dataclass(frozen=True)
class MovementCapability:
    """A short-lived movement offer only in explicitly assisted Local sessions."""
    slot: str
    controller_instance_id: str
    transport_epoch: int
    session_epoch: int
    round_sequence: int
    subject_generation: int
    ship_generation: int
    observation_revision: int
    control_binding_observed: bool
    available: bool
    permission_epoch: str | None
    valid_for_ms: int
    missing_predicates: tuple[str, ...]
    x: float | None = None
    y: float | None = None
    speed: float | None = None
    sequence: int | None = None
    clear_axes: int | None = None
    routes: tuple[TaskRoute, ...] = ()


@dataclass(frozen=True)
class MovementResult:
    """An attempt/refusal receipt, never delivery or gameplay confirmation."""
    slot: str
    status: str
    reason: str
    action_id: str
    delivery_confirmed: bool
    acknowledged: bool
    gameplay_effect_confirmed: bool


def _subject(value: Any) -> OwnSubject | None:
    if value is None:
        return None
    _exact(value, set(OwnSubject.__dataclass_fields__))
    _integer(value['player_id'], 0, 253)
    _integer(value['client_id'], 0, 2147483647)
    components = ('control_net_id', 'transform_net_id', 'info_net_id')
    for name in components:
        _integer(value[name], 1, 4294967295)
    if len({value[name] for name in components}) != 3:
        _reject()
    return OwnSubject(**value)


def _finite(value: Any) -> None:
    if type(value) not in (int, float):
        _reject()
    try:
        if not math.isfinite(struct.unpack('!f', struct.pack('!f', value))[0]):
            _reject()
    except (OverflowError, struct.error):
        _reject()


MATCH_MODES = frozenset('Standard SoloPVP FFA StopAndGo HotPotato HideAndSeek Speedrun CaptureTheFlag '
                        'NaturalDisasters RoomRush KingOfTheZones Quiz TheMindGame BedWars Deathrace '
                        'Mingle Snowdown DoomTag'.split())


def _playfield(field: dict[str, Any], view: dict[str, Any]) -> None:
    """Only the public room map and this player's own mode prompt can cross the boundary."""
    _exact(field, {'map', 'mode', 'skeld', 'places', 'systems', 'cue', 'provider'})
    number = _integer(field['map'], 0, 255)
    provider = field['provider']
    if (provider not in ('Stock', 'Custom', 'LevelImposter', 'Submerged') or
            provider == 'Stock' and number > 5 or
            provider == 'LevelImposter' and number != 7 or
            provider == 'Submerged' and number != 6 or
            field['skeld'] is not (number == 0 and provider == 'Stock')):
        _reject()
    _integer(field['systems'], 0, (1 << 59) - 1)
    if field['systems'] & ~(((1 << 22) - 1) | (1 << 57) | (1 << 58)):
        _reject()
    if (type(field['mode']) is not str or field['mode'] not in MATCH_MODES or
            type(field['places']) is not list or len(field['places']) > 48):
        _reject()
    ids = set()
    for point in field['places']:
        _exact(point, {'id', 'room', 'name', 'x', 'y', 'radius'})
        key = _integer(point['id'], 64, 121)
        _integer(point['room'], 0, 255)
        for k in ('x', 'y', 'radius'):
            _finite(point[k])
        extent = 500 if provider in ('LevelImposter', 'Custom') else 50
        if (key in ids or not -extent <= point['x'] <= extent or not -extent <= point['y'] <= extent or
                not .25 <= point['radius'] <= 2.0 or type(point['name']) is not str or
                not re.fullmatch(r'[A-Za-z0-9_]{1,40}', point['name'])):
            _reject()
        ids.add(key)
    cue = field['cue']
    if cue is None:
        return
    keys = {'goals', 'stop_axes', 'carrier', 'target', 'question', 'selection'}
    if type(cue) is dict and 'snow' in cue:
        if field['mode'] != 'Snowdown':
            _reject()
        keys.add('snow')
        panel = cue['snow']
        _exact(panel, {'balls', 'coins', 'points', 'shop', 'cost', 'capacity', 'interval', 'thrown'})
        _integer(panel['thrown'], 0, 65535)
        _integer(panel['capacity'], 0, 20)
        _integer(panel['interval'], 0, 30)
        _integer(panel['balls'], 0, 10)
        _integer(panel['coins'], 0, 20)
        _integer(panel['points'], 0, 20)
        _integer(panel['shop'], 0, 3)
        _integer(panel['cost'], 1 if panel['shop'] else 0, 20 if panel['shop'] else 0)
    if type(cue) is dict and 'shortcut' in cue:
        keys.add('shortcut')
        pair = cue['shortcut']
        if (field['mode'] != 'Deathrace' or field['provider'] != 'Stock' or field['map'] != 1 or
                type(pair) is not list or pair not in ([1, 8], [4, 5]) or any(type(i) is not int for i in pair)):
            _reject()
    if type(cue) is dict and 'escape' in cue:
        if field['mode'] == 'Standard':
            _reject()
        keys.add('escape')
        _integer(cue['escape'], 0, 8)
    if type(cue) is dict and 'mind' in cue:
        if field['mode'] != 'TheMindGame':
            _reject()
        keys.add('mind')
        panel = cue['mind']
        _exact(panel, {'kind', 'budget', 'lot'})
        _integer(panel['budget'], -1, 102)
        _integer(panel['lot'], 0, 10)
        if panel['kind'] not in ('pick', 'bid', 'shop'):
            _reject()
        if panel['kind'] == 'bid':
            if panel['budget'] < 0 or panel['lot'] < 1:
                _reject()
            _integer(cue.get('selection'), 0, panel['budget'])
        else:
            if panel['budget'] != -1 or panel['lot'] != 0:
                _reject()
            if panel['kind'] == 'pick':
                _integer(cue.get('selection'), 1, 15)
            else:
                _integer(cue.get('selection'), -1, -1)
    _exact(cue, keys)
    _integer(cue['stop_axes'], 0, 15)
    _integer(cue['selection'], -1, 102 if 'mind' in keys else 99)
    target = _integer(cue['target'], -1, 14)
    if type(cue['carrier']) is not bool or type(cue['goals']) is not list or len(cue['goals']) > 16:
        _reject()
    if target != -1:
        marked = field['mode'] == 'DoomTag' or (field['mode'] == 'HotPotato' and cue['carrier'])
        if (not marked or type(view['nearby']) is not list or
                not any(type(e) is dict and e.get('id') == target for e in view['nearby'])):
            _reject()

    def text(value, limit):
        if (type(value) is not str or len(value) > limit or
                any(c in '<>\\' or ord(c) < 32 for c in value) or (value and field['mode'] != 'Quiz')):
            _reject()

    text(cue['question'], 184)
    for goal in cue['goals']:
        _exact(goal, {'place', 'need', 'count', 'answer'})
        if _integer(goal['place'], 64, 121) not in ids:
            _reject()
        _integer(goal['need'], 0, 15)
        _integer(goal['count'], -1, 15)
        text(goal['answer'], 80)


def _instruments(view: dict[str, Any]) -> dict[str, Any]:
    """Validate the compact wire block before handing it to a single bot."""
    panel = view['instruments']
    if type(panel) is dict and 'field' in panel:
        _exact(panel, {'camera', 'monitors', 'field'})
        if panel['field'] is not None:
            _playfield(panel['field'], view)
        else:
            panel = {k: v for k, v in panel.items() if k != 'field'}
    else:
        _exact(panel, {'camera', 'monitors'})
    station, feeds = panel['camera'], panel['monitors']
    if station is not None:
        _exact(station, {'id', 'room', 'x', 'y', 'range', 'from_below', 'reachable', 'from_step', 'to_step'})
        for key in ('id', 'room'):
            _integer(station[key], 11, 11)
        for key in ('from_step', 'to_step'):
            _integer(station[key], 0, 0)
        for key in ('x', 'y', 'range'):
            _finite(station[key])
        if (not .25 <= station['range'] <= 1.8 or type(station['reachable']) is not bool or
                type(station['from_below']) is not bool):
            _reject()
    if feeds is not None:
        activity = view['activity'] or {}
        current = activity.get('current') or {}
        if (type(feeds) is not list or len(feeds) != 4 or not station or not station['reachable'] or
                view['dead'] is not False or view['in_vent'] is not False or view['meeting'] is not None or
                view['nearby'] != [] or view['bodies'] != [] or
                activity.get('moving') is not False or current.get('kind') != 'watch_cams' or
                current.get('state') != 'interacting' or any(a['system'] in (3, 8, 14) for a in view['alarms'])):
            _reject()
        names = {'Admin corridor', 'MedBay corridor', 'Navigation junction', 'Reactor junction'}
        for feed in feeds:
            _exact(feed, {'corridor', 'suits', 'bodies'})
            if type(feed['corridor']) is not str or feed['corridor'] not in names:
                _reject()
            names.remove(feed['corridor'])
            for key, low, limit in (('suits', 0, 14), ('bodies', -1, 15)):
                if type(feed[key]) is not list or len(feed[key]) > limit:
                    _reject()
                for color in feed[key]:
                    _integer(color, low, 17)
    # Keep the internal player API separate from the bounded wire schema.
    return {**{k: v for k, v in view.items() if k != 'instruments'}, **panel}


def _motion(value: Any) -> OwnMotion | None:
    if value is None:
        return None
    _exact(value, set(OwnMotion.__dataclass_fields__))
    for name in ('sequence', 'quantized_x', 'quantized_y'):
        _integer(value[name], 0, 65535)
    _integer(value['revision'], 1)
    for name in ('received_at_ms', 'sample_age_ms'):
        _integer(value[name])
    for name in ('x', 'y'):
        _finite(value[name])
        expected = value['quantized_' + name] / 65535 * 100 - 50
        if abs(value[name] - expected) > 0.00002:
            _reject()
    if value['kind'] not in ('transform_data', 'snap_to'):
        _reject()
    return OwnMotion(**value)


def _options(value: Any) -> OwnGeneralOptions | None:
    if value is None:
        return None
    _exact(value, set(OwnGeneralOptions.__dataclass_fields__))
    _integer(value['role_id'], 0, 622)
    if 461 < value['role_id'] < 500:
        _reject()
    _integer(value['death_reason'], -1, 65535)
    _integer(value['revision'], 1)
    if type(value['dead']) is not bool:
        _reject()
    for name in ('kill_cooldown', 'raw_speed'):
        _finite(value[name])
    return OwnGeneralOptions(**value)


def _tasks(value: Any, assignment: bool) -> OwnTaskAssignment | OwnTaskProgress | None:
    if value is None:
        return None
    fields = {'entries', 'assignment_sequence', 'delivery_ordinal'} if assignment else {'entries'}
    _exact(value, fields)
    entries = value['entries']
    if type(entries) is not list or len(entries) > 64:
        _reject()
    result = []
    seen: set[int] = set()
    for index, entry in enumerate(entries):
        _exact(entry, {'task_id', 'map_task_index'} if assignment else {'task_id', 'complete'})
        _integer(entry['task_id'], 0, 4294967295)
        if entry['task_id'] in seen or (assignment and entry['task_id'] != index):
            _reject()
        seen.add(entry['task_id'])
        if assignment:
            _integer(entry['map_task_index'], 0, 255)
            result.append(OwnTaskAssignmentEntry(**entry))
        else:
            if type(entry['complete']) is not bool:
                _reject()
            result.append(OwnTaskProgressEntry(**entry))
    if assignment:
        _integer(value['assignment_sequence'], 1)
        _integer(value['delivery_ordinal'], 1)
        return OwnTaskAssignment(value['assignment_sequence'], value['delivery_ordinal'], tuple(result))
    return OwnTaskProgress(tuple(result))


def _meeting(value: Any) -> OwnMeetingReceipt | None:
    if value is None:
        return None
    _exact(value, set(OwnMeetingReceipt.__dataclass_fields__))
    if (value['kind'] not in ('unknown', 'start_received', 'spawn_received',
            'voting_complete_received', 'close_received', 'despawn_received')
            or value['in_meeting'] is not None or value['observation_only'] is not True
            or value['ordinary_mobility_available'] is not False):
        _reject()
    _integer(value['revision'])
    if value['meeting_net_id'] is not None:
        _integer(value['meeting_net_id'], 1, 4294967295)
    if value['received_at_ms'] is not None:
        _integer(value['received_at_ms'])
    if value['kind'] == 'unknown':
        if value['revision'] != 0 or value['meeting_net_id'] is not None or value['received_at_ms'] is not None:
            _reject()
    elif value['revision'] < 1:
        _reject()
    if value['kind'] not in ('unknown', 'start_received') and value['meeting_net_id'] is None:
        _reject()
    return OwnMeetingReceipt(**value)


def _traversal(value: Any) -> OwnTraversal | None:
    if value is None:
        return None
    _exact(value, set(OwnTraversal.__dataclass_fields__))
    _integer(value['revision'])
    if (value['in_vent'] is not None or value['on_ladder'] is not None
            or value['observation_only'] is not True
            or value['ordinary_mobility_available'] is not False):
        _reject()
    vent = value['vent']
    ladder = value['ladder']
    for event, fields in ((vent, OwnVentReceipt.__dataclass_fields__),
                          (ladder, OwnLadderReceipt.__dataclass_fields__)):
        if event is None:
            continue
        _exact(event, set(fields))
        _integer(event['delivery_ordinal'], 1)
        if event['received_at_ms'] is not None:
            _integer(event['received_at_ms'])
    if vent is not None:
        if vent['kind'] not in ('enter_received', 'exit_received', 'boot_received'):
            _reject()
        _integer(vent['vent_id'], -2147483648, 2147483647)
    if ladder is not None:
        _integer(ladder['ladder_id'], 0, 255)
        _integer(ladder['sequence_id'], 0, 255)
    if value['revision'] != max(0, 0 if vent is None else vent['delivery_ordinal'],
                               0 if ladder is None else ladder['delivery_ordinal']):
        _reject()
    return OwnTraversal(value['revision'], None, None,
        None if vent is None else OwnVentReceipt(**vent),
        None if ladder is None else OwnLadderReceipt(**ladder), True, False)


@dataclass(frozen=True)
class RuntimeCleanup:
    process_exited: bool
    streams_completed: bool
    forced_termination: bool
    source_drain_confirmed: bool
    returncode: int | None


class IndependentRuntimeSession:
    """One event-loop-owned process; no background thread or model.

    Caller cancellation revokes observations and initiates owned cleanup. Keep the
    event loop alive and await close() to establish the final cleanup result.
    The private helper mode starts empty and requires an explicit add for each guest.
    """
    def __init__(self, config: IndependentRuntimeConfig):
        config.validate()
        self._config = config
        self._slots = set(config.slots)
        self._process: asyncio.subprocess.Process | None = None
        self._launch_task: asyncio.Task[None] | None = None
        self._close_task: asyncio.Task[RuntimeCleanup] | None = None
        self._read_task: asyncio.Task[None] | None = None
        self._stderr_task: asyncio.Task[None] | None = None
        self._lock = asyncio.Lock()
        self._pending: tuple[int, str, str | None, asyncio.Future[Any]] | None = None
        self._next_request = 0
        self._failure: str | None = None
        self._started = self._closing = False
        self._stopped_ack: bool | None = None
        self._sidecar: str | None = None
        self._controllers: dict[str, str] = {}
        self._match_owners: dict[str, tuple[int, str]] = {}
        self._snapshots: dict[str, ParticipantSnapshot] = {}
        self._observations: dict[str, ParticipantObservation] = {}
        self._epochs: dict[str, tuple[int, int, int]] = {}
        self._observation_received_at: dict[str, float] = {}
        self._stopping_slots: set[str] = set()
        self._actor_drains: dict[str, bool] = {}
        self._forced = False
        self._cleanup: RuntimeCleanup | None = None

    @property
    def config(self) -> IndependentRuntimeConfig:
        return self._config

    @property
    def runtime_started(self) -> bool:
        return self._started and not self._closing and self._failure is None

    @property
    def failure(self) -> str | None:
        return self._failure

    @property
    def process_id(self) -> int | None:
        return self._process.pid if self._process is not None else None

    @property
    def snapshots(self) -> dict[str, ParticipantSnapshot]:
        return dict(self._snapshots)

    @property
    def observations(self) -> dict[str, ParticipantObservation]:
        return dict(self._observations)

    @property
    def observation_received_at(self) -> dict[str, float]:
        """Local event-loop monotonic receipt times, not renewed by property reads."""
        return dict(self._observation_received_at)

    @property
    def cleanup(self) -> RuntimeCleanup | None:
        return self._cleanup

    def _revoke_observations(self, slot: str | None = None) -> None:
        for label, value in tuple(self._observations.items()):
            if slot is None or label == slot:
                self._observations[label] = replace(value, available=False, subject=None,
                    motion=None, general_options=None, task_assignment=None, task_progress=None, traversal=None, meeting=None,
                    session_epoch=0, round_sequence=0, subject_generation=0, ship_generation=0)

    def _revoke(self, slot: str | None = None) -> None:
        self._revoke_observations(slot)
        for label, value in tuple(self._snapshots.items()):
            if slot is None or label == slot:
                self._snapshots[label] = replace(value, state='terminal', subject=None,
                    subject_bound=False, joined_observed=False, ready_attempt_returned=False)

    def _fail(self, code: str) -> None:
        self._failure = self._failure or code
        self._revoke()
        if self._pending is not None:
            future = self._pending[3]
            if not future.done():
                future.set_exception(IndependentRuntimeError(self._failure))
        self._ensure_close()

    def _ensure_close(self) -> asyncio.Task[RuntimeCleanup]:
        if self._close_task is None:
            self._closing = True
            self._revoke()
            self._close_task = asyncio.create_task(self._close_owned())
        return self._close_task

    async def start(self) -> None:
        if self._launch_task is not None or self._closing:
            raise IndependentRuntimeError('runtime-already-used')
        self.config.validate()
        self._launch_task = asyncio.create_task(self._launch())
        try:
            await asyncio.shield(self._launch_task)
        except asyncio.CancelledError:
            self._fail('startup-cancelled')
            raise

    async def _launch(self) -> None:
        try:
            # create_subprocess_exec uses shell=False; no caller-supplied mode/args.
            self._process = await asyncio.create_subprocess_exec(
                str(self.config.dotnet_path), str(self.config.dll_path),
                '--experimental-independent-lan', stdin=asyncio.subprocess.PIPE,
                stdout=asyncio.subprocess.PIPE, stderr=asyncio.subprocess.PIPE,
                **({'creationflags': 0x08000000} if os.name == 'nt' and self.config.private_match else {}),
                limit=MAX_FRAME + 1)
            self._read_task = asyncio.create_task(self._read_stdout())
            self._stderr_task = asyncio.create_task(self._drain_stderr())
            if self._closing:
                return
            await self._request('start', run_id=self.config.run_id,
                address=self.config.address, port=self.config.port,
                slots=list(self.config.slots), max_participants=self.config.max_participants,
                private_test_confirmed=True, **({} if self.config.private_host_pid is None else
                    {'private_host_pid': self.config.private_host_pid}),
                **({'private_match': True} if self.config.private_match else {}))
        except Exception:
            self._fail('startup-failed')
            raise IndependentRuntimeError('startup-failed') from None

    async def lobby(self) -> PrivateLobby:
        if self.config.private_host_pid is None or not self.runtime_started:
            raise IndependentRuntimeError('private-lobby-unavailable')
        return await self._request('lobby')

    async def add_actor(self, slot: str) -> bool:
        """Request one new client. True means accepted for connection, not joined."""
        if self.config.private_host_pid is None or not self.runtime_started:
            raise IndependentRuntimeError('private-lobby-unavailable')
        if type(slot) is not str or not _LABEL.fullmatch(slot) or slot in self._slots:
            raise IndependentRuntimeError('invalid-participant-labels')
        if self._lock.locked():
            raise IndependentRuntimeError('runtime-busy')
        self._slots.add(slot)  # Lifecycle events may precede the command response.
        accepted = await self._request('add_actor', slot=slot)
        if not accepted:
            self._slots.remove(slot)
        return accepted

    async def choose_lobby_seats(self, capacity: int) -> bool:
        if (not self.config.private_match or not self.runtime_started or
                type(capacity) is not int or capacity not in (10, 15)):
            raise IndependentRuntimeError('match-unavailable')
        return await self._request('match_seats', capacity=capacity)

    async def match_run(self, running: bool) -> bool:
        if not self.config.private_match or type(running) is not bool or not self.runtime_started:
            raise IndependentRuntimeError('match-unavailable')
        return await self._request('match_run', running=running)

    async def match_view(self, slot: str) -> dict[str, Any]:
        self._check_slot(slot)
        if not self.config.private_match or slot in self._stopping_slots:
            raise IndependentRuntimeError('match-unavailable')
        return await self._request('match_view', slot=slot)

    async def match_input(self, frame: dict[str, Any], kind: str, target: int = -1,
                          number: int = 0, text: str = '') -> tuple[str, int]:
        slot = frame.get('slot')
        self._check_slot(slot)
        if (not self.config.private_match or slot in self._stopping_slots or
                frame.get('run_id') != self.config.run_id or not frame.get('permission') or
                self._match_owners.get(slot) != (frame.get('generation'), frame.get('owner'))):
            return 'expired', 0
        if (type(kind) is not str or not re.fullmatch(r'[a-z_]{1,24}', kind) or
                type(target) is not int or not -1 <= target <= 255 or
                type(number) is not int or not -1 <= number <= 65535 or
                type(text) is not str or len(text) > 120):
            raise IndependentRuntimeError('invalid-match-input')
        return await self._request('match_input', slot=slot, permission=frame['permission'],
                                   kind=kind, target=target, number=number, text=text)

    async def snapshot(self, slot: str) -> ParticipantSnapshot:
        self._check_slot(slot)
        return await self._request('snapshot', slot=slot)

    async def movement_capability(self, slot: str) -> MovementCapability:
        """Ask for a fresh offer or the missing movement predicates."""
        self._check_slot(slot)
        return await self._request('movement_capability', slot=slot)

    async def propose_movement(self, original: ParticipantObservation,
            direction_x: float, direction_y: float, duration_ms: int,
            permission_epoch: str | None = None) -> MovementResult:
        """Propose a bounded direction, never an absolute position.

        Only the exact currently cached observation object may be submitted.
        Local argument errors do not invalidate an otherwise healthy runtime.
        The controller independently revalidates identity, freshness and proof.
        """
        try:
            if type(original) is not ParticipantObservation:
                _reject()
            if type(original.slot) is not str or original.slot not in self._slots:
                _reject()
            directions = []
            for direction in (direction_x, direction_y):
                _finite(direction)
                if not -1 <= direction <= 1:
                    _reject()
                directions.append(struct.unpack('!f', struct.pack('!f', direction))[0])
            # Validate the exact binary32 values the C# typed input receives, so rounding
            # cannot turn a locally accepted boundary vector into a protocol-wide failure.
            direction_x, direction_y = directions
            if direction_x * direction_x + direction_y * direction_y > 1:
                _reject()
            _integer(duration_ms, 1, 100)
            if permission_epoch is not None:
                _uuid(permission_epoch)
        except IndependentRuntimeError:
            raise IndependentRuntimeError('invalid-movement-argument') from None
        if not self.runtime_started or original.slot in self._stopping_slots:
            return self._local_movement_result(original.slot, 'refused', 'runtime_unavailable')
        if self._observations.get(original.slot) is not original or not original.available:
            return self._local_movement_result(original.slot, 'stale', 'stale_observation')
        # No await occurs between checking the original and entering _request.
        # One bounded command is admitted; concurrent callers receive runtime-busy.
        return await self._request('move', slot=original.slot,
            controller_instance_id=original.controller_instance_id,
            transport_epoch=original.transport_epoch, session_epoch=original.session_epoch,
            round_sequence=original.round_sequence, subject_generation=original.subject_generation,
            ship_generation=original.ship_generation, observation_revision=original.observation_revision,
            permission_epoch=permission_epoch, direction_x=direction_x,
            direction_y=direction_y, duration_ms=duration_ms)

    @staticmethod
    def _local_movement_result(slot: str, status: str, reason: str) -> MovementResult:
        return MovementResult(slot, status, reason, str(uuid4()), False, False, False)

    async def stop_actor(self, slot: str) -> bool:
        """Return the actor's reported source drain, not process/pipe completion."""
        self._check_slot(slot)
        if slot in self._stopping_slots:
            raise IndependentRuntimeError('actor-already-stopping')
        if self._lock.locked():
            raise IndependentRuntimeError('runtime-busy')
        self._stopping_slots.add(slot)
        self._revoke(slot)
        return await self._request('stop_actor', slot=slot)

    def _check_slot(self, slot: str) -> None:
        if type(slot) is not str or slot not in self._slots:
            raise IndependentRuntimeError('unknown-slot')
        if not self.runtime_started:
            raise IndependentRuntimeError('runtime-unavailable')

    async def _request(self, kind: str, /, **fields: Any) -> Any:
        # Reject caller concurrency rather than accumulating unbounded lock waiters.
        # Only the one owned close task may wait for an existing request to finish.
        if kind != 'stop' and self._lock.locked():
            raise IndependentRuntimeError('runtime-busy')
        try:
            async with self._lock:
                if self._failure is not None or (self._closing and kind != 'stop'):
                    raise IndependentRuntimeError('runtime-unavailable')
                if self._process is None or self._process.stdin is None:
                    raise IndependentRuntimeError('runtime-unavailable')
                self._next_request += 1
                if self._next_request > 2147483647:
                    _reject()
                request = self._next_request
                frame = json.dumps(dict(version=2, type=kind, request_id=request, **fields),
                                   separators=(',', ':'), allow_nan=False).encode('utf-8')
                if len(frame) > MAX_FRAME:
                    _reject()
                future = asyncio.get_running_loop().create_future()
                self._pending = (request, kind, fields.get('slot'), future)
                try:
                    async with asyncio.timeout(self.config.request_timeout):
                        self._process.stdin.write(frame + b'\n')
                        await self._process.stdin.drain()
                        return await future
                finally:
                    self._pending = None
                    # Consume errors if pipe writes failed before awaiting the future.
                    if future.done() and not future.cancelled():
                        future.exception()
                    elif not future.done():
                        future.cancel()
        except asyncio.CancelledError:
            self._fail('request-cancelled')
            raise
        except Exception as error:
            self._fail('request-timeout' if isinstance(error, TimeoutError) else 'request-failed')
            # Preserve the first local reason (never propagate frame content).
            raise IndependentRuntimeError(self._failure) from None

    async def _read_stdout(self) -> None:
        assert self._process is not None and self._process.stdout is not None
        buffer = bytearray()
        try:
            while True:
                chunk = await self._process.stdout.read(4096)
                if not chunk:
                    if buffer or self._stopped_ack is None:
                        self._fail('unexpected-runtime-eof')
                    return
                for byte in chunk:
                    if byte == 10:
                        if not buffer:
                            _reject()
                        self._receive(_decode(bytes(buffer)))
                        buffer.clear()
                    else:
                        if len(buffer) >= MAX_FRAME:
                            _reject()
                        buffer.append(byte)
        except asyncio.CancelledError:
            raise
        except Exception:
            self._fail('invalid-runtime-output')
            # Continue bounded discard so a faulted parser cannot backpressure
            # process exit. Invalid bytes never become observations again.
            try:
                while await self._process.stdout.read(4096):
                    pass
            except Exception:
                pass

    async def _drain_stderr(self) -> None:
        assert self._process is not None and self._process.stderr is not None
        try:
            while await self._process.stderr.read(4096):
                pass  # Bounded discard. No endpoints, exception text or payload retained.
        except asyncio.CancelledError:
            raise
        except Exception:
            self._fail('runtime-stderr-failed')

    def _identity(self, value: dict[str, Any]) -> None:
        sidecar = _uuid(value['sidecar_instance_id'])
        if self._sidecar is None:
            self._sidecar = sidecar  # Participant events may precede runtime_started.
        elif self._sidecar != sidecar:
            _reject()

    def _receive(self, value: dict[str, Any]) -> None:
        if value.get('version') != 2 or type(value.get('version')) is not int:
            _reject()
        request = _integer(value.get('request_id'), 0, 2147483647)
        kind = value.get('type')
        if type(kind) is not str:
            _reject()
        base = {'version', 'type', 'request_id'}
        if kind == 'error':
            _exact(value, base | {'code'})
            if request != 0 or value['code'] != 'protocol-error':
                _reject()
            self._fail('runtime-protocol-error')
            return
        if self._stopped_ack is not None:
            _reject()
        pending = self._pending
        if request != 0:
            if pending is None or pending[0] != request or pending[3].done():
                _reject()
            expected = {'start': 'runtime_started', 'snapshot': 'participant_lifecycle',
                        'lobby': 'lobby', 'add_actor': 'actor_requested',
                        'match_run': 'match_running', 'match_view': 'match_view',
                        'match_input': 'match_result', 'match_seats': 'match_seats_result',
                        'stop_actor': 'actor_stopped', 'stop': 'stopped',
                        'movement_capability': 'movement_capability',
                        'move': 'movement_result'}[pending[1]]
            if kind != expected:
                _reject()
        elif kind not in ('participant_lifecycle', 'participant_observation'):
            _reject()
        result: Any = None
        if kind == 'runtime_started':
            extra = set() if self.config.private_host_pid is None else {'assisted_movement_enabled'}
            if self.config.private_match:
                extra.update(('match_version', 'personal_view_version'))
                if (value.get('match_version') != 6 or
                        _integer(value.get('personal_view_version')) != PERSONAL_VIEW_VERSION):
                    _reject()
            _exact(value, base | {'sidecar_instance_id', 'gameplay_enabled', 'live_compatibility_verified'} | extra)
            if extra and value['assisted_movement_enabled'] is not True:
                _reject()
            self._identity(value)
            if (self._started or value['gameplay_enabled'] is not self.config.private_match
                    or value['live_compatibility_verified'] is not False):
                _reject()
            self._started = True
        elif kind == 'match_seats_result':
            _exact(value, base | {'confirmed'})
            if not self.config.private_match or type(value['confirmed']) is not bool:
                _reject()
            result = value['confirmed']
        elif kind == 'match_running':
            _exact(value, base | {'running'})
            if not self.config.private_match or type(value['running']) is not bool:
                _reject()
            result = value['running']
        elif kind in ('match_view', 'match_result'):
            if not self.config.private_match or pending is None or value.get('slot') != pending[2]:
                _reject()
            if kind == 'match_result':
                _exact(value, base | {'slot', 'result', 'action_id'})
                result = value['result'], _integer(value['action_id'])
                if result[0] not in ('queued', 'expired', 'busy') or bool(result[1]) != (result[0] == 'queued'):
                    _reject()
            else:
                result = self._personal_view(value, base)
        elif kind == 'actor_requested':
            _exact(value, base | {'slot', 'accepted'})
            if (pending is None or value['slot'] != pending[2] or type(value['accepted']) is not bool
                    or (not value['accepted'] and value['slot'] in self._controllers)):
                _reject()
            result = value['accepted']
        elif kind == 'lobby':
            fields = set(PrivateLobby.__dataclass_fields__)
            if not self.config.private_match:
                fields.discard('authority')
            _exact(value, base | fields)
            result = PrivateLobby(**{name: value[name] for name in fields})
            if (type(result.available) is not bool or result.authority not in ('current', 'waiting', 'closed', 'lost')
                    or result.available and result.authority != 'current'):
                _reject()
            _integer(result.capacity, int(result.available), 15 if result.available else 0)
            _integer(result.occupied, int(result.available), result.capacity)
            _integer(result.active, 0, self.config.max_participants)
            _integer(result.confirmed, 0, min(result.active, max(0, result.occupied - 1)))
            free = min(result.capacity - result.occupied, self.config.max_participants - result.active)
            if _integer(result.addable, 0, free) != (free if result.confirmed == result.active else 0):
                _reject()
        elif kind == 'participant_lifecycle':
            result = self._lifecycle(value, base)
            if request and pending is not None and result.slot != pending[2]:
                _reject()
            previous = self._snapshots.get(result.slot)
            if (not result.ready_attempt_returned or previous is None
                    or previous.subject != result.subject
                    or (previous.transport_epoch, previous.session_epoch, previous.round_sequence)
                    != (result.transport_epoch, result.session_epoch, result.round_sequence)):
                self._revoke_observations(result.slot)
            self._snapshots[result.slot] = result
            if self._closing or self._failure or result.slot in self._stopping_slots:
                self._revoke(result.slot)
                result = self._snapshots[result.slot]
        elif kind == 'participant_observation':
            if request != 0:
                _reject()
            observation = self._observation(value, base)
            self._observations[observation.slot] = observation
            self._observation_received_at[observation.slot] = asyncio.get_running_loop().time()
            if self._closing or self._failure or observation.slot in self._stopping_slots:
                self._revoke_observations(observation.slot)
        elif kind in ('movement_capability', 'movement_result'):
            if pending is None or type(value.get('slot')) is not str or value['slot'] != pending[2]:
                _reject()
            result = (self._movement_capability(value, base) if kind == 'movement_capability'
                      else self._movement_result(value, base))
        elif kind in ('actor_stopped', 'stopped'):
            _exact(value, base | ({'drained', 'slot'} if kind == 'actor_stopped' else {'drained'}))
            if type(value['drained']) is not bool:
                _reject()
            result = value['drained']
            if kind == 'actor_stopped':
                slot = value['slot']
                if type(slot) is not str or pending is None or slot != pending[2]:
                    _reject()
                self._actor_drains[slot] = result
                self._revoke(slot)
            else:
                self._stopped_ack = result
                if not result:
                    # A negative receipt is a valid reply to the owned stop
                    # request. Keep the failure, but let the runtime finish
                    # closing its pipes and exit within the shutdown timeout.
                    self._failure = self._failure or 'source-drain-unconfirmed'
        else:
            _reject()
        if request and pending is not None and not pending[3].done():
            pending[3].set_result(result)

    def _personal_view(self, value: dict[str, Any], base: set[str]) -> dict[str, Any]:
        _exact(value, base | {'slot', 'label', 'generation', 'run_id', 'owner', 'phase', 'status',
            'room', 'round', 'owned', 'ready_requested', 'paused', 'fault', 'closed',
            'lost_host', 'events', 'permission', 'speech', 'view', 'lobby_voice'})
        _exact(value['room'], {'capacity', 'occupied', 'map', 'mode'})
        value.update(value.pop('room'))
        _integer(value['map'], 0, 255)
        _integer(value['mode'], 0, 18)
        slot, generation, owner = value['slot'], _integer(value['generation']), value['owner']
        if (value['run_id'] != self.config.run_id or not re.fullmatch(r'EHRAI(0[1-9]|1[0-4])', value['label'])
                or not re.fullmatch(r'[a-f0-9]{32}', owner) or (owner == '0' * 32) != (generation == 0)
                or value['phase'] not in ('closed', 'lobby', 'countdown', 'intro', 'playing', 'meeting', 'ended')
                or not _REASON.fullmatch(value['status']) or value['fault'] and not _REASON.fullmatch(value['fault'])):
            _reject()
        old = self._match_owners.get(slot)
        if (old and (generation < old[0] or (generation == old[0]) != (owner == old[1])) or
                generation and any(other != slot and other_owner == owner
                                   for other, (_, other_owner) in self._match_owners.items())):
            _reject()
        self._match_owners[slot] = generation, owner
        _integer(value['round'])
        _integer(value['occupied'], 0, _integer(value['capacity'], 0, 15))
        if any(type(value[key]) is not bool for key in
               ('owned', 'ready_requested', 'paused', 'closed', 'lost_host')):
            _reject()
        if len(value['events']) > 32 or len(value['speech']) > 24:
            _reject()
        for event in value['events']:
            _exact(event, {'id', 'action', 'round', 'tick', 'kind', 'outcome', 'detail'})
        for line in value['speech']:
            _exact(line, {'sequence', 'player', 'text'})
            _integer(line['player'], 0, 14)
            if type(line['text']) is not str or not 1 <= len(line['text']) <= 120:
                _reject()
        view = value['view']
        lobby = value['lobby_voice']
        if lobby is not None:
            if (view is not None or value['phase'] != 'lobby' or value['status'] != 'lobby' or
                    not generation or not value['owned'] or value['paused'] or value['closed'] or
                    value['lost_host'] or value['speech'] or type(value['permission']) is not str or
                    not re.fullmatch(r'[a-f0-9]{32}', value['permission'])):
                _reject()
            _exact(lobby, {'player', 'color', 'version', 'epoch', 'messages', 'map', 'mode'})
            _integer(lobby['map'], 0, 255)
            _integer(lobby['mode'], 0, 18)
            _integer(lobby['color'], -1, 17)
            _integer(lobby['epoch'])
            me = _integer(lobby['player'], 0, 14)
            last = _integer(lobby['version'])
            if type(lobby['messages']) is not list or len(lobby['messages']) > 6:
                _reject()
            previous = 0
            for line in lobby['messages']:
                _exact(line, {'sequence', 'player', 'text', 'color'})
                _integer(line['color'], -1, 17)
                previous = _integer(line['sequence'], previous + 1, last)
                if (_integer(line['player'], 0, 14) == me or type(line['text']) is not str or
                        not 1 <= len(line['text']) <= 120 or line['text'][0] in '/!' or
                        any(c in '<>\\' or ord(c) < 32 for c in line['text'])):
                    _reject()
        elif view is None:
            if value['permission'] is not None or value['speech']:
                _reject()
        else:
            if (not value['owned'] or value['paused'] or not value['ready_requested'] or
                    not generation or not re.fullmatch(r'[a-f0-9]{32}', value['permission'])):
                _reject()
            _exact(view, {'tick', 'revision', 'life', 'player', 'dead', 'in_vent', 'inside', 'area', 'color',
                          'x', 'y', 'walk', 'powers', 'can_sabotage', 'errors', 'nearby', 'bodies', 'tasks',
                          'alarms', 'button', 'vents', 'meeting', 'activity', 'instruments'})
            _integer(view['player'], 0, 14)
            for key in ('tick', 'revision', 'life'):
                _integer(view[key], 1)
            if value['speech'] and (view['dead'] or not view['meeting'] or value['phase'] != 'meeting'):
                _reject()
            value = dict(value, view=_instruments(view))
        return value

    def _movement_capability(self, value: dict[str, Any], base: set[str]) -> MovementCapability:
        fields = set(MovementCapability.__dataclass_fields__)
        if value.get('available') is not True:
            fields -= {'x', 'y', 'speed', 'sequence', 'clear_axes', 'routes'}
        _exact(value, base | fields)
        controller = _uuid(value['controller_instance_id'])
        if self._controllers.get(value['slot']) != controller:
            _reject()
        for name in ('transport_epoch', 'session_epoch', 'round_sequence',
                     'subject_generation', 'ship_generation', 'observation_revision'):
            _integer(value[name])
        if type(value['control_binding_observed']) is not bool:
            _reject()
        if value['available'] is True:
            observation = self._observations.get(value['slot'])
            if (self.config.private_host_pid is None or not value['control_binding_observed']
                    or value['missing_predicates'] != [] or observation is None or not observation.available
                    or any(value[k] != getattr(observation, k) for k in ('controller_instance_id',
                        'transport_epoch', 'session_epoch', 'round_sequence', 'subject_generation',
                        'ship_generation', 'observation_revision'))):
                _reject()
            _uuid(value['permission_epoch'])
            _integer(value['valid_for_ms'], 1, 150)
            _integer(value['sequence'], 0, 65535)
            _integer(value['clear_axes'], 1, 15)
            for name in ('x', 'y', 'speed'):
                _finite(value[name])
            if not (-23 < value['x'] < 19 and -19 < value['y'] < 7 and 1 <= value['speed'] <= 20):
                _reject()
            return MovementCapability(**{k: value[k] for k in fields - {'routes', 'missing_predicates'}},
                missing_predicates=(), routes=_task_routes(value['routes'], observation.task_assignment))
        if (value['available'] is not False or value['permission_epoch'] is not None
                or _integer(value['valid_for_ms']) != 0):
            _reject()
        missing = value['missing_predicates']
        if (type(missing) is not list or len(missing) > len(_MISSING_MOVEMENT_PREDICATES)
                or any(type(item) is not str or item not in _MISSING_MOVEMENT_PREDICATES for item in missing)
                or len(set(missing)) != len(missing)
                or not _UNPROVEN_MOVEMENT_PREDICATES.issubset(missing)):
            _reject()
        if value['control_binding_observed'] == ('own_control_binding' in missing):
            _reject()
        return MovementCapability(**{name: tuple(missing) if name == 'missing_predicates'
                                     else value[name] for name in fields})

    @staticmethod
    def _movement_result(value: dict[str, Any], base: set[str]) -> MovementResult:
        fields = set(MovementResult.__dataclass_fields__)
        _exact(value, base | fields)
        status, reason = value['status'], value['reason']
        if (type(status) is not str or status not in _MOVEMENT_REASONS
                or type(reason) is not str or reason not in _MOVEMENT_REASONS[status]):
            _reject()
        _uuid(value['action_id'])
        for name in ('delivery_confirmed', 'acknowledged', 'gameplay_effect_confirmed'):
            if value[name] is not False:
                _reject()
        return MovementResult(**{name: value[name] for name in fields})

    def _lifecycle(self, value: dict[str, Any], base: set[str]) -> ParticipantSnapshot:
        fields = set(ParticipantSnapshot.__dataclass_fields__)
        _exact(value, base | fields)
        if value['run_id'] != self.config.run_id:
            _reject()
        self._identity(value)
        slot = value['slot']
        if type(slot) is not str or slot not in self._slots:
            _reject()
        controller = _uuid(value['controller_instance_id'])
        if slot in self._controllers and self._controllers[slot] != controller:
            _reject()
        if any(other != slot and identity == controller for other, identity in self._controllers.items()):
            _reject()
        self._controllers[slot] = controller
        if type(value['state']) is not str or value['state'] not in _STATES:
            _reject()
        for field_name in ('transport_epoch', 'session_epoch', 'round_sequence'):
            _integer(value[field_name])
        transport, session, round_sequence = (value[name] for name in
            ('transport_epoch', 'session_epoch', 'round_sequence'))
        prior_transport, prior_session, prior_round = self._epochs.get(slot, (0, 0, 0))
        if transport < prior_transport or (session and session < prior_session):
            _reject()
        if session and session == prior_session and round_sequence and round_sequence < prior_round:
            _reject()
        self._epochs[slot] = (transport, session or prior_session,
            round_sequence if session > prior_session else max(round_sequence, prior_round))
        for field_name in ('joined_observed', 'subject_bound', 'ready_attempt_returned',
                           'cleanup_completed', 'cleanup_faulted'):
            if type(value[field_name]) is not bool:
                _reject()
        for field_name in ('gameplay_enabled', 'live_compatibility_verified', 'action_ownership_available'):
            if value[field_name] is not False:
                _reject()
        reason = value['reason']
        if reason is not None and (type(reason) is not str or not _REASON.fullmatch(reason)):
            _reject()
        subject = _subject(value['subject'])
        if value['subject_bound'] != (subject is not None):
            _reject()
        if subject is not None:
            for name in ('transport_epoch', 'session_epoch', 'round_sequence'):
                _integer(value[name], 1)
            # Controller UUIDs alone do not establish distinct game actors.
            # All live slots in this process share a lobby. Player IDs, client
            # IDs and network objects are three different namespaces, but
            # control, transform and player-info objects share the last one.
            if not (self._closing or self._failure or slot in self._stopping_slots):
                own_objects = {subject.control_net_id, subject.transform_net_id, subject.info_net_id}
                for other_slot, snapshot in self._snapshots.items():
                    other = snapshot.subject
                    if other_slot == slot or other is None:
                        continue
                    if (subject.client_id == other.client_id or subject.player_id == other.player_id
                            or not own_objects.isdisjoint((other.control_net_id, other.transform_net_id,
                                                           other.info_net_id))):
                        _reject()
        if value['ready_attempt_returned'] and (not value['subject_bound']
                or not value['joined_observed'] or value['state'] != 'ready_attempt_returned'):
            _reject()
        if value['state'] == 'ready_attempt_returned' and not value['ready_attempt_returned']:
            _reject()
        terminal = value['state'] == 'terminal'
        if terminal and (subject is not None or value['joined_observed'] or value['ready_attempt_returned']):
            _reject()
        if (value['cleanup_completed'] or value['cleanup_faulted']) and not terminal:
            _reject()
        previous = self._snapshots.get(slot)
        if previous is not None and previous.state == 'terminal' and not terminal and slot not in self._stopping_slots and not self._closing:
            _reject()
        return ParticipantSnapshot(**{key: subject if key == 'subject' else value[key] for key in fields})

    def _observation(self, value: dict[str, Any], base: set[str]) -> ParticipantObservation:
        fields = set(ParticipantObservation.__dataclass_fields__)
        _exact(value, base | fields)
        if value['run_id'] != self.config.run_id:
            _reject()
        self._identity(value)
        slot = value['slot']
        if type(slot) is not str or slot not in self._slots:
            _reject()
        controller = _uuid(value['controller_instance_id'])
        lifecycle = self._snapshots.get(slot)
        # The host publishes lifecycle first, including before runtime_started.
        if lifecycle is None or self._controllers.get(slot) != controller:
            _reject()
        if type(value['available']) is not bool or value['observation_only'] is not True or value['action_ownership_available'] is not False:
            _reject()
        for name in ('transport_epoch', 'session_epoch', 'round_sequence', 'subject_generation', 'ship_generation'):
            _integer(value[name])
        if value['transport_epoch'] != lifecycle.transport_epoch:
            _reject()
        _integer(value['observation_revision'], 1)
        previous = self._observations.get(slot)
        if previous is not None and value['observation_revision'] <= previous.observation_revision:
            _reject()
        projections = dict(subject=_subject(value['subject']), motion=_motion(value['motion']),
            general_options=_options(value['general_options']),
            task_assignment=_tasks(value['task_assignment'], True),
            task_progress=_tasks(value['task_progress'], False), traversal=_traversal(value['traversal']), meeting=_meeting(value['meeting']))
        if not value['available']:
            if any(item is not None for item in projections.values()):
                _reject()
            if any(value[name] != 0 for name in ('session_epoch', 'round_sequence', 'subject_generation', 'ship_generation')):
                _reject()
        else:
            for name in ('transport_epoch', 'session_epoch', 'round_sequence', 'ship_generation'):
                _integer(value[name], 1)
            if projections['subject'] is None or projections['traversal'] is None or projections['meeting'] is None:
                _reject()
            # Locally revoked lifecycle may coexist with an already-in-flight frame;
            # accept its shape/identity then discard its availability at the caller.
            if not (self._closing or self._failure or slot in self._stopping_slots):
                if not lifecycle.ready_attempt_returned or lifecycle.subject != projections['subject']:
                    _reject()
                if any(getattr(lifecycle, name) != value[name] for name in ('transport_epoch', 'session_epoch', 'round_sequence')):
                    _reject()
        return ParticipantObservation(**{key: projections[key] if key in projections else value[key] for key in fields})

    async def close(self) -> RuntimeCleanup:
        """Cancellation does not cancel the owned shutdown task; await again later."""
        return await asyncio.shield(self._ensure_close())

    async def _close_owned(self) -> RuntimeCleanup:
        if self._launch_task is not None:
            try:
                await asyncio.shield(self._launch_task)
            except Exception:
                pass
        process = self._process
        if process is None:
            self._cleanup = RuntimeCleanup(True, True, False, False, None)
            return self._cleanup
        try:
            async with asyncio.timeout(self.config.shutdown_timeout):
                if self._started and self._failure is None and process.returncode is None:
                    await self._request('stop')
                if process.stdin is not None:
                    process.stdin.close()
                    await process.stdin.wait_closed()
                await process.wait()
                await self._join_streams()
        except Exception:
            self._failure = self._failure or 'shutdown-incomplete'
            self._revoke()
            if process.returncode is None:
                self._forced = True
                try:
                    process.kill()
                except ProcessLookupError:
                    pass
                except OSError:
                    self._failure = 'process-termination-failed'
            # Keep ownership until actual child exit. A kill is never source drain.
            await process.wait()
            try:
                async with asyncio.timeout(self.config.shutdown_timeout):
                    await self._join_streams()
            except Exception:
                for task in (self._read_task, self._stderr_task):
                    if task is not None and not task.done():
                        task.cancel()
                await asyncio.gather(*(task for task in (self._read_task, self._stderr_task)
                                       if task is not None), return_exceptions=True)
        streams = all(task is not None and task.done() and not task.cancelled()
                      and task.exception() is None for task in (self._read_task, self._stderr_task))
        self._cleanup = RuntimeCleanup(process.returncode is not None, streams, self._forced,
            self._stopped_ack is True and process.returncode == 0 and streams and not self._forced
            and self._failure is None, process.returncode)
        return self._cleanup

    async def _join_streams(self) -> None:
        await asyncio.gather(*(asyncio.shield(task) for task in (self._read_task, self._stderr_task)
                               if task is not None))
