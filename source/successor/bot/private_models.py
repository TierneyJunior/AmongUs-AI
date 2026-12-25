"""Private Local model inventory. Only the host may choose a chat model."""
from __future__ import annotations

from collections import deque
from dataclasses import dataclass
import http.client
import json
import re
import socket
import threading
import time

from http_response_deadline import arm
from private_engine import BUILTIN
from local_model_setup import SMALL_MODEL as FAST, MODEL as WRITER, reviewed_inventory_row, strict_json

LFM = 'ehr-lab-lfm:1.2b'
INSTRUCT = 'ehr-lab-instruct:4b'
# The verified Qwen3-4B-Instruct-2507 local import. Never grant a
# close ballot to an arbitrary chat model or a replacement under this tag.
INSTRUCT_DIGEST = 'c0da26bca542ac57d91252e21c217f9e1367cb7bf2ab7d822b29bad2a632502f'
LFM_NAMES = (LFM, 'lfm2.5:1.2b', 'lfm2.5:latest')
MIXED = 'mixed'
MODELS = (FAST, WRITER, 'hybrid')
TAG = re.compile(r'[a-z0-9][a-z0-9_.-]*(?:/[a-z0-9][a-z0-9_.-]*)?:[a-z0-9][a-z0-9_.-]*')
LIMIT = 262144


class ReplyTimes:
    """Local end-to-end times for accepted jobs. No guest, text or decision data."""
    def __init__(self):
        self._times = deque(maxlen=512)
        self.summary = {}

    def add(self, elapsed_ms):
        if type(elapsed_ms) is not int or elapsed_ms < 0:
            return
        self._times.append(elapsed_ms)
        values = sorted(self._times)
        n = len(values)
        self.summary = dict(samples=n, p50Ms=values[(n - 1) // 2],
                            p95Ms=values[(95 * n - 1) // 100], maxMs=values[-1])


def candidates(payload):
    """Return small, explicitly local GGUF tags and their manifest identities.

    Extra models are speech experiments only. Never use a cloud alias,
    a remote registry address, an ambiguous tag or an embedding model.
    """
    rows = payload.get('models') if type(payload) is dict else None
    if type(rows) is not list or len(rows) > 128:
        return {}
    valid, seen = {}, set()
    for row in rows:
        if type(row) is not dict:
            continue
        name, digest = row.get('name'), row.get('digest')
        if type(name) is not str or len(name) > 96 or not TAG.fullmatch(name):
            continue
        if name in seen:
            valid.pop(name, None)
            continue
        seen.add(name)
        details = row.get('details')
        if (name == BUILTIN or row.get('model', name) != name or row.get('remote_host', '') != '' or
                row.get('remote_model', '') != '' or row.get('cloud') or 'cloud' in name or
                'embed' in name or '..' in name or type(details) is not dict or
                details.get('format') != 'gguf' or type(digest) is not str or
                not re.fullmatch('[0-9a-f]{64}', digest) or type(row.get('size')) is not int or
                not 0 < row['size'] <= 3 << 30):
            continue
        if name in (FAST, WRITER) and not reviewed_inventory_row(name, row):
            continue
        if name == INSTRUCT and (digest != INSTRUCT_DIGEST or details.get('family') != 'qwen3'):
            continue
        if name in LFM_NAMES and details.get('family') != 'lfm2':
            continue
        valid[name] = digest
    return valid


def inventory(timeout=1.5):
    """No proxy, redirect, pull or service start. Called off the game thread."""
    if timeout <= 0:
        return {}
    deadline = time.monotonic() + timeout
    connection = http.client.HTTPConnection('127.0.0.1', 11434, timeout=timeout)
    try:
        connection.request('GET', '/api/tags')
        response = connection.getresponse()
        if response.status != 200:
            return {}
        body = bytearray()
        while len(body) <= LIMIT and time.monotonic() < deadline:
            part = response.read1(min(8192, LIMIT+1-len(body)))
            if not part:
                return candidates(strict_json(bytes(body)))
            body.extend(part)
        return {}
    except (OSError, http.client.HTTPException, ValueError, TypeError, RecursionError):
        return {}
    finally:
        connection.close()


def local_models():
    """The existing strategy and diagnostic presets remain Qwen-only."""
    installed = inventory()
    return tuple(tag for tag in (FAST, WRITER) if tag in installed)


class Warmup:
    """One optional empty, local load per selection. No scene or guest data."""
    def __init__(self, digest, model=WRITER):
        self.digest, self.model = digest, model
        self.stopped = threading.Event()
        self.sock = None
        self.thread = threading.Thread(target=self._load, name='private-voice-load', daemon=True)
        self.result = 'waiting'
        self.ms = 0

    def start(self):
        self.thread.start()

    def cancel(self):
        self.stopped.set()
        sock = self.sock
        if sock is not None:
            try:
                sock.shutdown(socket.SHUT_RDWR)
            except OSError:
                pass

    def _load(self):
        before = time.monotonic()
        connection = http.client.HTTPConnection('127.0.0.1',11434, timeout=17.)
        timer = None
        self.result = 'unavailable'
        try:
            if self.stopped.is_set() or inventory(.75).get(self.model) != self.digest:
                return
            body = json.dumps(dict(model=self.model, stream=False, options=dict(num_ctx=1280),
                                   keep_alive='3m')).encode('ascii')
            connection.connect()
            self.sock = connection.sock
            timer = arm(connection, before + 18.)
            if self.stopped.is_set():
                return
            connection.request('POST', '/api/chat', body=body, headers={'Content-Type':'application/json'})
            response = connection.getresponse()
            if response.status != 200:
                return
            data = strict_json(response.read(4097))
            if (type(data) is dict and data.get('model') == self.model and data.get('done') is True
                    and data.get('done_reason') == 'load' and not data.get('eval_count')):
                self.result = 'ready'
        except (OSError, http.client.HTTPException, TypeError, ValueError, RecursionError):
            pass
        finally:
            self.sock = None
            if timer:
                timer.cancel()
            connection.close()
            self.ms = round(1000*(time.monotonic()-before))
            if self.stopped.is_set():
                self.result = 'cancelled'


def voice_options(installed):
    # FAST still decides trips and votes. It repeatedly echoed private
    # notes as speech, including when planning was turned off.
    if not any(t in installed for t in (FAST, WRITER)):
        return ()
    qwen = tuple(t for t in (WRITER, INSTRUCT) if t in installed)
    lfm = next((t for t in LFM_NAMES if t in installed), '')
    extras = sorted(t for t in installed if t not in (*MODELS, BUILTIN, INSTRUCT, *LFM_NAMES) and TAG.fullmatch(t))
    if not qwen and not (lfm or extras):
        return ()
    # Without a 4B voice the host can still opt into another installed
    # model. Do not send chat to an arbitrary tag as the default.
    standard = (qwen[:1] or ('',)) + ((lfm,) if lfm else ()) + ((MIXED,) if lfm and qwen else ()) + qwen[1:]
    return standard + tuple(extras[:12])


def badge(tag):
    if tag == BUILTIN:
        return 'Built-in Qwen'
    if tag == MIXED:
        return 'Mixed'
    if tag == INSTRUCT:
        return 'Qwen 4B Instruct'
    if tag in LFM_NAMES:
        return 'LFM 1.2B'
    if tag in (FAST, WRITER):
        return 'Qwen 4B' if tag == WRITER else 'Qwen 0.6B'
    if not tag:
        return 'Off'
    # An experimental label is inert. Only a position in the installed
    # inventory can ever be selected. No display string is a command.
    return tag if len(tag) <= 24 else tag[:14] + '..' + tag[-8:]


def origin(tag):
    return 'qwen' if tag in (FAST, WRITER, BUILTIN) else 'lfm' if tag in LFM_NAMES else 'other'


def preset(choices, installed):
    """Pin only the selected speech tags. Never persist a guest, transcript or game setting."""
    options = voice_options(installed)
    if not options or set(choices) != {'lobby_voice', 'meeting_voice'}:
        return None
    tags = set()
    for mode in choices.values():
        if type(mode) is not str or mode not in options:
            return None
        if not mode:
            continue
        if mode == MIXED:
            tags.update((options[0], next(t for t in LFM_NAMES if t in installed)))
        else:
            tags.add(mode)
    return dict(version=1, choices=choices, identities={tag: installed[tag] for tag in sorted(tags)})


def restored(saved, installed):
    if type(saved) is dict and type(saved.get('choices')) is dict and type(saved.get('version')) is int:
        if saved == preset(saved['choices'], installed):
            return saved['choices']
    return {}


@dataclass(frozen=True)
class Channel:
    mode: str
    tags: tuple
    engines: tuple

    def index(self, slot):
        # Slots survive a rematch. Don't assign by role, color, discussion
        # order, chat content, or another guest's performance.
        if len(self.tags) < 2:
            return 0
        suffix = slot.rsplit('-', 1)[-1]
        return (int(suffix) - 1) % 2 if suffix.isascii() and suffix.isdecimal() else 0

    def tag(self, slot):
        return self.tags[self.index(slot)]

    def engine(self, slot):
        return self.engines[self.index(slot)]
