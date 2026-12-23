from __future__ import annotations

import json
import math
import socket
import time
import unicodedata
from typing import Any

import chat_awareness
import social_reasoning
from ollama_client import choose_chat_message

CHAT_ACTION_PORT = 47785
MAX_CHAT_LENGTH = 120
ALLOWED_CONTEXTS = {"lobby", "meeting"}
MEETING_SEND_STATES = {"Open", "Discussion", "NotVoted", ""}


def _plain_chat(text: object) -> str | None:
    """Match native chat admission. Never repair a command into a reply."""
    if type(text) is not str or len(text) > MAX_CHAT_LENGTH:
        return None
    if any(unicodedata.category(c) in {'Cc', 'Cf', 'Cs', 'Zl', 'Zp'} for c in text):
        return None
    candidate = text.strip()
    if not candidate or candidate.startswith(('/', '\uff0f')) or '<' in candidate and '>' in candidate:
        return None
    # Native string.Length counts UTF-16 code units, including surrogate pairs.
    if len(text.encode('utf-16-le')) > 2 * MAX_CHAT_LENGTH:
        return None
    return candidate


def _focused_chat_ready(state: dict, bridge: dict) -> bool:
    # Validate the native ChatSnapshotDto before legacy fallback or coercion.
    chat = state.get('chat')
    player = state.get('self')
    if not (state.get('ready') is True and type(chat) is dict and type(player) is dict
            and player.get('alive') is True and player.get('connected') is True
            and type(bridge.get('chatTelemetryVersion')) is int and bridge['chatTelemetryVersion'] == 2
            and type(bridge.get('chatActionPort')) is int and bridge['chatActionPort'] == CHAT_ACTION_PORT
            and chat.get('available') is True and chat.get('context') in ('meeting','lobby')
            and chat.get('state') == 'Open'):
        return False
    meeting = chat['context'] == 'meeting'
    return chat.get('meeting') is meeting and chat.get('lobby') is (not meeting)


def chat_send_guard(state: dict, text: str) -> str | None:
    """Return a stable rejection code, or None when native send is allowed."""
    import changeling_skill
    if changeling_skill.modal_blocks(state):
        return 'changeling-modal-blocks-conversation'
    if _plain_chat(text) is None:
        return "invalid-text"
    bridge = state.get('bridge') or {}
    if 'protocol' in bridge and not _focused_chat_ready(state, bridge):
        return "focused-chat-unavailable"
    snapshot = chat_awareness.chat_snapshot(state)
    if not bool(snapshot.get("available")) or not chat_awareness.chat_telemetry_available(state):
        return "chat-unavailable"
    context = chat_awareness.chat_context(state)
    if context not in ALLOWED_CONTEXTS:
        return "no-chat-context"
    if context == "meeting" and snapshot.get("state") not in MEETING_SEND_STATES:
        return "chat-context-closed"
    self_state = state.get("self") or {}
    if self_state.get("alive") is False or self_state.get("connected") is False or self_state.get("disconnected") is True:
        return "local-player-ineligible"
    return None


def chat_request_payload(text: str) -> dict[str, Any]:
    candidate = _plain_chat(text)
    if candidate is None:
        raise ValueError("invalid-text")
    return {"action": "send_chat", "text": candidate}


def public_chat_context(state: dict, world_context=None, *, limit: int = 8) -> dict[str, Any]:
    """Project public conversation plus the local player's own private objective."""
    chat=social_reasoning.public_chat(state,limit,envelope=world_context)
    local_visible=chat_awareness.local_visible_messages(state,world_context,limit=limit)
    player_messages=[m for m in chat['messages'] if m['kind']=='message']
    return {
        "self": social_reasoning.chat_identity(state),
        "chat": chat,
        "trigger": social_reasoning.public_trigger(state,chat),
        "localVisibleTrigger": ({"reason":"new-reviewed-historical-own-visible-content", "contentOnly":True}
                                if state.get('localVisibleChatTrigger') is True and local_visible else {}),
        "meeting": social_reasoning.public_meeting(state),
        "nearbyPlayers": [],
        "strategy": social_reasoning.context(state,world_context),
        "speakingPolicy": {
            "modelChoosesWhetherToSend": True,
            "replyToFreshSocialChat": True,
            "repeatedRepliesAreAllowed": True,
            "recentPlayerMessageCount": len(player_messages),
        },
    }


def choose_message(state: dict, world_context=None) -> dict[str, str | bool | None]:
    """Give Qwen one uncensored send/no-send decision for the current public context.

    Repetition is intentionally not a Python-level rejection: the model sees the full
    recent chat and trigger and owns the conversational choice. Transport guards still
    apply to messages Qwen elects to send.
    """
    context = public_chat_context(state,world_context)
    if (state.get('localVisibleChatTrigger') is True
            and not context['strategy']['legitimateMemory']['localVisibleChat']):
        # The scheduled local-content job cannot outlive its final prompt rows.
        # A separate marker or public trigger is not replacement authority.
        return {"send": False, "message": None, "reason": 'local-visible-trigger-unavailable'}
    try:
        result = choose_chat_message(context)
    except (RuntimeError, ValueError, KeyError, TypeError) as exc:
        return {"send": False, "message": None, "reason": f"no-send:{exc}"}
    send = result.get("send") is True
    message = result.get("message")
    reason = str(result.get("reason") or "").strip()[:240]
    if not send:
        return {"send": False, "message": None, "reason": reason}
    if any(item.get('audience') != 'public'
           for item in context['strategy']['legitimateMemory']['localVisibleChat']):
        # Prompts cannot prove non-disclosure, including paraphrases. Until an
        # independent audience source exists, a decision exposed to own-visible
        # unknown/private content stays internal even alongside a public trigger.
        return {"send": False, "message": None, "reason": 'local-visible-audience-unverified'}
    rejection = chat_send_guard(state, message)
    if rejection:
        return {"send": False, "message": None, "reason": rejection}
    return {"send": True, "message": message.strip(), "reason": reason}


def guarded_chat_payload(original: dict, current: dict, text: str) -> dict:
    """Bind exactly this text to the original public conversation and player."""
    from wire_protocol import require_conversation
    intent = require_conversation(original, current, 'send_chat')
    if '_task_update' in original:
        # Only the controller creates this tuple. JSON fields are never authority.
        offer = original['_task_update']
        if (not task_update_valid(offer,current) or text != task_update_text(offer)):
            raise RuntimeError('task update no longer available')
    for snapshot in (original, current):
        rejection = chat_send_guard(snapshot, text)
        if rejection:
            raise RuntimeError(rejection)
    if 'protocol' in (original.get('bridge') or {}):
        import meeting_awareness
        context = chat_awareness.chat_context(original)
        if context != chat_awareness.chat_context(current):
            raise RuntimeError('stale-chat-context')
        for snapshot in (original, current):
            game = snapshot.get('game') or {}
            if context == 'meeting':
                meeting = snapshot.get('meeting') or {}
                if (not meeting_awareness.focused_participant(snapshot)
                        or meeting.get('meetingToken') != original['meeting']['meetingToken']
                        or meeting.get('phase') not in ('Discussion','NotVoted')
                        or meeting.get('resultsPublished') is not False):
                    raise RuntimeError('focused chat meeting unavailable')
            elif game.get('meeting') is not False or game.get('lobby') is not True:
                raise RuntimeError('focused chat lobby unavailable')
    before = chat_awareness.chat_snapshot(original)
    now = chat_awareness.chat_snapshot(current)
    token = before.get("executionContextToken")
    if not isinstance(token, str) or not token.strip():
        raise RuntimeError("chat execution context unavailable; rebuild and relaunch the bridge")
    local_id = (original.get("self") or {}).get("id")
    if (local_id is None or (current.get("self") or {}).get("id") != local_id
            or token != now.get("executionContextToken")
            or chat_awareness.chat_context(original) != chat_awareness.chat_context(current)):
        raise RuntimeError("stale-chat-context")
    role_token=social_reasoning.guarded_token(original,current)
    payload = chat_request_payload(text)
    if intent is not None:payload['intentToken']=intent
    if '_task_update' in original:
        index, instance, _, step = original['_task_update'][1]
        payload.update(action='share_task_update', taskIndex=index, taskInstanceId=instance, taskStep=step)
    if role_token is not None:payload["roleContextToken"]=role_token
    payload.update(executionContextToken=token, localPlayerId=local_id,
                   stateObservedAtUnixMs=(current.get("bridge") or {}).get("stateObservedAtUnixMs"))
    return payload


def send_chat(sock: socket.socket, payload: dict, *, timeout: float = 5.0, port: int = CHAT_ACTION_PORT) -> dict:
    """Send once and require a bounded, complete acknowledgement.

    A failed read after send is an uncertain outcome, not permission to retry.
    The caller treats every exception as unknown delivery.
    """
    if type(timeout) not in (int, float) or not math.isfinite(timeout) or not 0 < timeout <= 5:
        raise ValueError("invalid chat timeout")
    from action_transport import read_ack
    payload = dict(payload)
    wire = (json.dumps(payload, separators=(",", ":"), allow_nan=False) + "\n").encode()
    if len(wire) > 65536:
        raise ValueError("chat request too large")
    if _plain_chat(payload.get("text")) is None:
        raise ValueError("invalid-text")
    if type(port) is not int or not 1 <= port <= 65535 or payload.get('action') not in ('send_chat', 'share_task_update'):
        raise ValueError('invalid chat action')
    deadline = time.monotonic() + timeout

    def remaining():
        value = deadline - time.monotonic()
        if value <= 0:
            raise TimeoutError("chat acknowledgement deadline expired")
        return value

    sock.settimeout(remaining())
    sock.sendall(wire)
    return read_ack(sock, port, payload, remaining)


# Only these fixed descriptions may reach the prompt or transport.
TASK_LABELS = {
    'CalibrateDistributor': 'Calibrate Distributor', 'DivertPower': 'Divert Power',
    'FixWiring': 'Fix Wiring', 'InspectSample': 'Inspect Sample',
    'PrimeShields': 'Prime Shields', 'StartReactor': 'Start Reactor',
    'SubmitScan': 'Submit Scan', 'UploadData': 'Upload Data',
    'UnlockManifolds': 'Unlock Manifolds',
}
MAX_TASKS = 64
TASK_MAX_AGE_MS = 90000


def _number(n, low=0, high=2**63-1):
    return type(n) is int and low <= n <= high


def _token(value):
    return type(value) is str and 0 < len(value) <= 128 and bool(value.strip())


def _task_view(state):
    """Project a bound, typed own task list. Never use completed counts alone."""
    from wire_protocol import require_protocol
    try:
        require_protocol(state, 'guarded_tasks')
        require_protocol(state, 'send_chat')
    except RuntimeError:
        return None
    from bridge_compatibility import SOURCE_BRIDGE_VERSION
    bridge = state['bridge']
    own, role, game, tasks = (state.get(k) for k in ('self', 'role', 'game', 'tasks'))
    if not all(type(x) is dict for x in (own, role, game, tasks)):
        return None
    chat = state.get('chat')
    if type(chat) is not dict or not _number(chat.get('taskUpdateVersion'), 1, 1):
        return None
    seq, stamp = bridge.get('stateSequence'), bridge.get('stateObservedAtUnixMs')
    owner = own.get('id')
    session, epoch = bridge.get('stateSession'), role.get('roundContextToken')
    m = game.get('map')
    if not (state.get('ready') is True and bridge.get('version') == SOURCE_BRIDGE_VERSION
            and _number(seq, 1) and _number(stamp, 1) and -500 <= int(time.time()*1000)-stamp <= 2000
            and _token(session) and _token(epoch) and _number(owner, 0, 254)
            and own.get('connected') is True and own.get('disconnected',False) is False
            and own.get('alive') is True and _number(role.get('localPlayerId'),0,254)
            and owner == role['localPlayerId'] and role.get('available') is True
            and role.get('localEligible') is True and role.get('visibility') == 'local'
            and _number(role.get('version'),3,3) and role.get('subRoles') == []
            and role.get('roleId') == role.get('roleName') == role.get('faction') == 'Crewmate'
            and role.get('adapterStatus') == 'focused-own-visible-panel'
            and role.get('compatibilityStatus') == 'focused-plain-crew'
            and game.get('started') is True and game.get('clientState') == 'Started'
            and game.get('lobby') is False and type(game.get('meeting')) is bool
            and type(m) is dict and _number(m.get('id'),0,0) and m.get('type') == 'Skeld'
            and _number(bridge.get('taskTelemetryVersion'),1,1)
            and _number(bridge.get('taskActionGuardVersion'),1,1)
            and tasks.get('available') is True and type(tasks.get('items')) is list
            and _number(tasks.get('total'),1,MAX_TASKS) and tasks['total'] == len(tasks['items'])
            and _number(tasks.get('completed'),0,MAX_TASKS)
            and _number(tasks.get('incomplete'),0,MAX_TASKS)):
        return None
    seen, rows = set(), {}
    completed = 0
    for index, row in enumerate(tasks['items']):
        if type(row) is not dict:
            return None
        instance, kind = row.get('instanceId'), row.get('taskType')
        if not (_number(row.get('index'),index,index) and _number(instance,-2**31,2**31-1)
                and instance and instance not in seen and _token(kind)
                and type(row.get('complete')) is bool):
            return None
        seen.add(instance)
        completed += int(row['complete'])
        if kind in TASK_LABELS:
            maximum = row.get('maxStep')
            if not (_number(maximum,1,10000) and _number(row.get('step'),0,maximum)
                    and row['complete'] is (row['step']==maximum)):
                return None
            rows[(index,instance,kind,maximum)] = row['step']
    if completed != tasks['completed'] or completed+tasks['incomplete'] != tasks['total']:
        return None
    return (session,epoch,owner),seq,stamp,rows


def _discussion(state):
    import meeting_awareness
    meeting = state.get('meeting')
    return (type(meeting) is dict and meeting.get('phase') == 'Discussion'
            and meeting.get('canVote') is False and meeting.get('localHasVoted') is False
            and meeting.get('resultsPublished') is False and _token(meeting.get('meetingToken'))
            and meeting_awareness.focused_participant(state))


def task_update_text(offer):
    return 'I have ' + TASK_LABELS[offer[1][2]] + ' checked off.'


def task_update_valid(offer, state):
    view = _task_view(state)
    if not view or not _discussion(state):
        return False
    if type(offer) is not tuple or len(offer) != 5:
        return False
    scope, key, seq, stamp, token = offer
    return (type(key) is tuple and len(key) == 4 and view[0] == scope and view[1] > seq and 0 <= view[2]-stamp <= TASK_MAX_AGE_MS
            and view[3].get(key) == key[3] and state['meeting']['meetingToken'] == token)


class TaskDiscussion:
    def __init__(self):
        self.previous = self.evidence = self.offer = self.epoch = None
        self.used = set()
        self.playing = False

    def observe(self, state, epoch, enabled):
        view = _task_view(state) if enabled else None
        was_playing, self.playing = self.playing, bool(view and not state["game"]["meeting"])
        previous, self.previous = self.previous, view
        if (not view or not previous or self.epoch != epoch or previous[0] != view[0]
                or view[1] < previous[1] or not 0 <= view[2]-previous[2] <= 2000
                or (view[1] == previous[1] and view != previous)):
            self.epoch = epoch
            self.evidence = self.offer = None
            return
        scope, seq, stamp, rows = view
        if state['game']['meeting']:
            if self.evidence and was_playing and _discussion(state):
                self.offer = (*self.evidence, state['meeting']['meetingToken'])
            self.evidence = None
            if self.offer and not task_update_valid(self.offer,state):
                self.offer = None
            return
        self.offer = None
        if self.evidence:
            _, key, _, at = self.evidence
            if rows.get(key) != key[3] or stamp-at > TASK_MAX_AGE_MS:
                self.evidence = None
        # A first observation of an already finished task cannot establish progress.
        if was_playing and seq > previous[1] and rows.keys() == previous[3].keys():
            done = [key for key, step in rows.items() if step == key[3] and previous[3][key] < step]
            if len(done) == 1:
                self.evidence = (scope,done[0],seq,stamp)

    def take(self, state):
        if not self.offer or not task_update_valid(self.offer,state):
            return None
        key = (self.offer[0],self.offer[-1])
        if key in self.used or len(self.used) >= 128:
            return None
        try:
            guarded_chat_payload(state, state, task_update_text(self.offer))
        except (RuntimeError,TypeError,ValueError,KeyError):
            return None
        self.used.add(key)
        offer,self.offer = self.offer,None
        return offer


def choose_task_update(state):
    import ollama_client
    offer = state['_task_update']
    silence = {'send':False, 'message':None, 'reason':'task-update-unavailable'}
    if not task_update_valid(offer,state):
        return silence
    message = task_update_text(offer)
    # Only a Boolean may cross back from the model. No model text becomes chat.
    try:
        result = ollama_client._call_structured([
            {'role':'system','content':(
                'You are in a team game discussion. Help teammates by sharing your verified '
                'recent task completion if useful. This is your first automated update this meeting. '
                'The proposed line is accurate. Choose send=true to share this update or send=false to stay silent.')},
            {'role':'user','content':message}],
            {'type':'object','properties':{'send':{'type':'boolean'}},
             'required':['send'],'additionalProperties':False}, temperature=0, max_output_tokens=16)
    except (ValueError,RuntimeError,KeyError,TypeError,OSError):
        return silence
    if type(result) is dict and set(result) == {'send'} and result['send'] is False:
        return {**silence,'reason':'model-chose-silence'}
    if type(result) is not dict or set(result) != {'send'} or result['send'] is not True:
        return silence
    return {'send':True,'message':message,'reason':'own-task-update'}
