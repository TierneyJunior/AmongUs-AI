"""Bounded anonymous pixel evidence consumer. No actor IDs, world joins or movement.

The reducer proposes color patches, not recognized players or bodies. This module
never opens a connection on import and never transmits or persists image pixels.
"""
from __future__ import annotations
import copy
import json
import math
import re
import time
from collections import deque
from bridge_compatibility import SOURCE_BRIDGE_VERSION

MAX_AGE_MS = 500
MAX_CANDIDATES = 12
GEOMETRY_DETECTOR = 'contrast-geometry-v1'
SHAPE_HYPOTHESES = frozenset(('upright-visor-like-unvalidated', 'horizontal-visor-like-unvalidated'))
_HEX = re.compile(r'[0-9a-f]{32}\Z')
GATE = 'own-camera-local-motion-calibration-missing'


def _dict(value):
    return value if isinstance(value, dict) else {}


def unknown(reason='unavailable'):
    return {'status': 'unavailable', 'reason': reason, 'evidenceAvailable': False,
            'recognitionValidated': False, 'compositionValidated': False,
            'occupancy': 'unknown', 'shapeEvidence': 'unavailable', 'candidates': [],
            'movementAvailable': False, 'movementGate': GATE}


def _observer(state):
    """Use the same local lifecycle for arming, capture and prompt admission."""
    game = _dict(state.get('game')); own = _dict(state.get('self'))
    session = _dict(state.get('bridge')).get('stateSession')
    token = _dict(state.get('role')).get('executionContextToken')
    if (state.get('ready') is not True or game.get('started') is not True
            or game.get('clientState') != 'Started' or game.get('lobby') is not False
            or game.get('meeting') is not False or _dict(state.get('meeting')).get('active') is not False
            or own.get('connected') is not True or own.get('alive') is not True or own.get('canMove') is not True
            or type(own.get('id')) is not int or not 0 <= own['id'] <= 255
            or not isinstance(session, str) or not 1 <= len(session) <= 128
            or not isinstance(token, str) or not 1 <= len(token) <= 128):
        return None
    return session, token, own['id']


def observation(state, *, wall=time.time):
    """Accept only this exact proposal schema; uncertain pixels never imply actors."""
    state = _dict(state); bridge = _dict(state.get('bridge')); raw = _dict(state.get('sceneObservation'))
    view = _dict(state.get('gameView'))
    stamp = bridge.get('stateObservedAtUnixMs'); age = raw.get('ageMs')
    if (bridge.get('version') != SOURCE_BRIDGE_VERSION
            or type(bridge.get('sceneObservationVersion')) is not int or bridge['sceneObservationVersion'] != 1
            or type(raw.get('schemaVersion')) is not int or raw['schemaVersion'] != 1
            or type(bridge.get('stateSequence')) is not int or bridge['stateSequence'] < 1
            or type(stamp) is not int or not 0 <= stamp <= 2**63 - 1
            or type(age) is not int or not 0 <= age < MAX_AGE_MS):
        return unknown('schema-or-freshness-unavailable')
    delta = wall() * 1000 - stamp
    if not math.isfinite(delta) or not -50 <= delta < MAX_AGE_MS or age + max(0, delta) >= MAX_AGE_MS:
        return unknown('expired')
    if (_observer(state) is None or view.get('eligible') is not True
            or view.get('faulted') is not False or view.get('callbackOutstanding') is not False
            or view.get('resourceOutstanding') is not False or view.get('status') != 'disabled'
            or type(view.get('version')) is not int or view['version'] != 1
            or type(view.get('observationVersion')) is not int or view['observationVersion'] != 1
            or not isinstance(view.get('contextToken'), str) or not 1 <= len(view['contextToken']) <= 128
            or view.get('result') != 'sampled-pixels-unverified'):
        return unknown('view-unavailable')
    constants = {'source': 'final-local-game-pixels', 'available': False, 'evidenceAvailable': True,
                 'status': 'unverified', 'recognitionValidated': False, 'compositionValidated': False,
                 'occupancy': 'unknown', 'association': 'none', 'coordinateSystem': 'normalized-top-left',
                 'sampling': '96x54-center-grid', 'movementAvailable': False, 'movementGate': GATE}
    if any(type(raw.get(key)) is not type(value) or raw[key] != value for key, value in constants.items()):
        return unknown('unreviewed-claims')
    for key in ('viewEpoch', 'frameHandle'):
        if not isinstance(raw.get(key), str) or not _HEX.fullmatch(raw[key]):
            return unknown('invalid-handle')
    if raw['viewEpoch'] != view.get('observationEpoch'):
        return unknown('view-epoch-mismatch')
    width, height = raw.get('width'), raw.get('height')
    if (type(width) is not int or type(height) is not int or not 0 < width <= 1920 or not 0 < height <= 1080
            or width * height > 2073600 or type(view.get('width')) is not int or type(view.get('height')) is not int
            or view.get('width') != width or view.get('height') != height):
        return unknown('invalid-size')
    candidates = raw.get('candidates')
    if not isinstance(candidates, list) or len(candidates) > MAX_CANDIDATES:
        return unknown('invalid-proposals')
    if raw.get('shapeEvidence') != ('unknown-proposals' if candidates else 'no-proposals'):
        return unknown('invalid-proposal-status')
    detector = raw.get('detector')
    geometry = 'detector' in raw
    if geometry and (not isinstance(detector, dict) or set(detector) != {'contract', 'validated'}
                     or detector.get('contract') != GEOMETRY_DETECTOR or detector.get('validated') is not False):
        return unknown('invalid-detector-contract')
    clean = []
    for index, item in enumerate(candidates):
        if (not isinstance(item, dict) or set(item) != ({'handle', 'kind', 'box', 'appearance', 'morphology'} if geometry else {'handle', 'kind', 'box', 'appearance'})
                or item.get('kind') != 'unknown' or item.get('handle') != f'{raw["frameHandle"]}:{index}'):
            return unknown('invalid-candidate')
        box = _dict(item.get('box')); appearance = _dict(item.get('appearance'))
        if set(box) != {'x', 'y', 'width', 'height'} or any(type(v) not in (int, float) or not 0 <= v <= 1 or not math.isfinite(v) for v in box.values()):
            return unknown('invalid-box')
        if not (0 <= box['x'] < 1 and 0 <= box['y'] < 1 and 0 < box['width'] <= 1 and 0 < box['height'] <= 1
                and box['x'] + box['width'] <= 1.000001 and box['y'] + box['height'] <= 1.000001):
            return unknown('invalid-box')
        if (set(appearance) != {'color', 'certainty', 'glyphs'}
                or appearance.get('color') not in (('red-dominant', 'green-dominant', 'blue-dominant', 'undetermined') if geometry else ('red-dominant', 'green-dominant', 'blue-dominant'))
                or appearance.get('certainty') != 'coarse-sampled-color' or appearance.get('glyphs') != 'unknown'):
            return unknown('invalid-appearance')
        if geometry:
            morphology = _dict(item.get('morphology'))
            if (set(morphology) != {'hypothesis', 'validation'}
                    or not isinstance(morphology.get('hypothesis'), str) or morphology['hypothesis'] not in SHAPE_HYPOTHESES
                    or morphology.get('validation') != 'unvalidated-geometry-only'):
                return unknown('invalid-morphology')
        clean.append(copy.deepcopy(item))
    return {**unknown(), 'status': 'unverified', 'reason': 'synthetic-only-proposals', 'evidenceAvailable': True,
            'shapeEvidence': raw['shapeEvidence'], 'candidates': clean, 'viewEpoch': raw['viewEpoch'],
            'frameHandle': raw['frameHandle'], 'ageMs': age + max(0, delta), 'width': width, 'height': height,
            'detector': GEOMETRY_DETECTOR if geometry else None}


def stamp(state):
    value = observation(state)
    return (value.get('viewEpoch'), value.get('frameHandle'), _dict(state.get('gameView')).get('contextToken')) if value['evidenceAvailable'] else None


def summary(state, *, wall=time.time):
    return summarize(observation(state, wall=wall))


def social_summary(state):
    # Stateless social prompts cannot establish that a raw frame is still held.
    # Unclassified patches supply no evidence about any meeting participant.
    return {'status': 'unavailable', 'evidenceAvailable': False,
            'visualRegions': 'unavailable', 'occupancy': 'unknown',
            'playerBehaviorEvidence': 'unavailable', 'actorObservations': [], 'supportsAccusation': False,
            'boundary': 'Unclassified visual regions do not establish any player, body, identity, action, guilt or innocence.'}


def summarize(value):
    """Prompt projection excludes even anonymous handles and native view tokens."""
    value = _dict(value)
    result = {key: copy.deepcopy(value.get(key)) for key in
              ('status', 'evidenceAvailable', 'recognitionValidated', 'compositionValidated', 'occupancy',
               'shapeEvidence', 'movementAvailable', 'movementGate')}
    result['colorPatches'] = [{'kind': 'unknown', 'box': copy.deepcopy(c['box']),
                             'appearance': copy.deepcopy(c['appearance'])} for c in value.get('candidates', [])]
    result['boundary'] = ('Sampled visual regions may be decorations, UI, overlap or actors. Geometry hypotheses are unvalidated and withheld here. No player/body recognition, '
                          'absence claim, identity, role, meeting-roster association or movement is supported. These are visual regions only, '
                          'not player-behavior evidence; do not accuse, exonerate, infer player actions, track or pursue from patches.')
    return result


def decision_current(world, state):
    """Scene-free decisions need no capture or visual adapter."""
    if _dict(state.get('sceneObservation')).get('evidenceAvailable') is not True:
        return True
    consumer = getattr(world, 'scene', None)
    return isinstance(consumer, SceneConsumer) and consumer.matches(state)


class SceneConsumer:
    """Transient frame-scoped evidence, discarded on gaps/cancel/context changes."""
    def __init__(self, *, wall=time.time, clock=time.monotonic):
        self.wall = wall; self.clock = clock; self.value = unknown(); self.scope = None; self.sequence = None
        self.retired = deque(maxlen=64); self.received_at = self.received_tick = None
        self._published = None

    def cancel(self):
        self._published = None
        handle = self.value.get('frameHandle')
        if handle is not None and handle not in self.retired: self.retired.append(handle)
        self.value = unknown('cancelled'); self.received_at = self.received_tick = None

    @staticmethod
    def _age_at(value, received_at, received_tick, now, tick):
        if received_at is None or now < received_at or tick < received_tick:
            return MAX_AGE_MS
        elapsed = max(now - received_at, tick - received_tick)
        return value['ageMs'] + elapsed * 1000

    def _age(self, now, tick):
        return self._age_at(self.value, self.received_at, self.received_tick, now, tick)

    @staticmethod
    def _scope(state):
        view = _dict(state.get('gameView'))
        return _observer(state), view.get('contextToken'), view.get('observationEpoch')

    @staticmethod
    def _same_frame(left, right):
        return all(left[k] == right[k] for k in left if k != 'ageMs')

    def matches(self, state):
        """Read-only check for the supervisor and inference worker. Never renew a sample."""
        held = self._published
        if held is None:
            return False
        scope, value, received_at, received_tick = held
        candidate = observation(state, wall=self.wall)
        return (candidate['evidenceAvailable'] and self._scope(state) == scope
                and self._same_frame(candidate, value)
                and self._age_at(value, received_at, received_tick, self.wall(), self.clock()) < MAX_AGE_MS
                and self._published is held)

    def update(self, state):
        scope = self._scope(state)
        sequence = _dict(state.get('bridge')).get('stateSequence')
        if scope != self.scope:
            self.cancel(); self.scope = scope; self.sequence = None
        now, tick = self.wall(), self.clock()
        value = observation(state, wall=lambda: now)
        if self.sequence is not None and (type(sequence) is not int or sequence < self.sequence):
            self.cancel(); return self.value
        if type(sequence) is int: self.sequence = sequence
        if not value['evidenceAvailable']:
            self.cancel(); self.value = value; return self.value
        handle = value['frameHandle']
        if handle in self.retired:
            self.cancel(); self.value = unknown('retired-frame'); return self.value
        if handle == self.value.get('frameHandle'):
            # One native handle names one immutable frame. A later publication
            # can reduce its remaining lifetime but cannot renew it.
            if not self._same_frame(value, self.value):
                self.cancel(); return self.value
            value['ageMs'] = max(value['ageMs'], self._age(now, tick))
            if not value['ageMs'] < MAX_AGE_MS:
                self.cancel(); return self.value
        else:
            self.cancel()
        self.value = value; self.received_at = now; self.received_tick = tick
        # Publish the complete read-only snapshot together. Workers never
        # consult a mixture of the old sample and the new receipt times.
        self._published = (scope, value, now, tick)
        return copy.deepcopy(self.value)

    def prompt(self):
        # World compact() may run later than observe_snapshot(). Never rejuvenate.
        if not self._age(self.wall(), self.clock()) < MAX_AGE_MS:
            self.cancel()
        return summarize(self.value)


class SceneRequest:
    """At most one opt-in capture per session, driven through its shared transport.

    No retry after an uncertain send. Session cancellation explicitly revokes the
    native transaction. A new process/configuration is required for another run.
    """
    def __init__(self, *, clock=time.monotonic, detector=None):
        if detector not in (None, GEOMETRY_DETECTOR):
            raise ValueError('unsupported scene detector')
        self.detector = detector
        self.clock = clock; self.stage = 'idle'; self.context = None; self.generation = None
        self.deadline = None; self.sequence = None; self.observer = None

    @property
    def done(self):
        return self.stage in ('done', 'cancelled', 'unavailable')

    def cancel(self, bridge):
        if self.stage in ('arming', 'capturing'):
            try: bridge.request('{"action":"view_disable"}', generation=self.generation)
            except Exception: pass
            self.stage = 'cancelled'

    def tick(self, bridge, state):
        if self.done: return self.stage
        view = _dict(state.get('gameView')); meta = _dict(state.get('bridge'))
        if self.deadline is None: self.deadline = self.clock() + 2
        if self.clock() >= self.deadline:
            self.cancel(bridge); self.stage = 'unavailable'; return self.stage
        seq = meta.get('stateSequence'); stamp = meta.get('stateObservedAtUnixMs')
        observer = _observer(state)
        if (type(stamp) is not int or not 0 <= stamp <= 2**63 - 1 or not -50 <= time.time()*1000-stamp < MAX_AGE_MS
                or observer is None or (self.observer is not None and observer != self.observer)
                or type(seq) is not int or seq < 1 or (self.sequence is not None and seq < self.sequence)):
            self.cancel(bridge); self.stage = 'unavailable'; return self.stage
        if seq == self.sequence: return self.stage
        self.sequence = seq
        if self.stage == 'idle' and 'sceneObservationVersion' not in meta and 'sceneObservation' not in state and 'gameView' not in state:
            return self.stage  # Cached foreign-owner/base layer: wait only to the fixed deadline.
        if (meta.get('version') != SOURCE_BRIDGE_VERSION or type(meta.get('sceneObservationVersion')) is not int
                or meta['sceneObservationVersion'] != 1 or view.get('eligible') is not True or view.get('faulted') is not False):
            self.cancel(bridge); self.stage = 'unavailable'; return self.stage
        if self.detector is not None and (not isinstance(view.get('sceneDetectors'), list)
                                          or self.detector not in view['sceneDetectors']):
            self.cancel(bridge); self.stage = 'unavailable'; return self.stage
        try:
            if self.stage != 'idle': bridge.check_generation(self.generation)
            if self.stage == 'idle':
                context = view.get('contextToken')
                if not isinstance(context, str) or not context or view.get('status') != 'disabled': return self.stage
                self.context = context; self.observer = observer; self.generation = bridge.generation; self.stage = 'arming'
                bridge.request(json.dumps({'action': 'view_arm', 'viewContext': context}), generation=self.generation)
            elif view.get('contextToken') != self.context:
                self.cancel(bridge)
            elif self.stage == 'arming' and view.get('status') == 'armed':
                token = view.get('armToken')
                if not isinstance(token, str) or not token: raise ValueError('missing arm')
                self.stage = 'capturing'
                request = {'action': 'view_observe_once', 'viewContext': self.context, 'viewArmToken': token}
                if self.detector is not None: request['sceneDetector'] = self.detector
                bridge.request(json.dumps(request), generation=self.generation)
            elif self.stage == 'capturing' and view.get('status') == 'disabled' and view.get('resourceOutstanding') is False and view.get('callbackOutstanding') is False:
                # Do not disable a successful fresh descriptor before its same-tick
                # consumer sees it. Native lease is already disarmed and retired.
                result = observation(state)
                self.stage = 'done' if result['evidenceAvailable'] and result.get('detector') == self.detector else 'unavailable'
        except Exception:
            self.cancel(bridge); self.stage = 'unavailable'
        return self.stage
