"""Conditional exile-seeking intention, not native task/death/winner authority.

Real bridge admission remains unavailable without complete normal UI binding and
custom-team proof. Positive test receipts are synthetic, never live evidence.
"""
from __future__ import annotations
from dataclasses import dataclass, field
import hashlib
import hmac
import json
import secrets
import threading
import time
import uuid
import native_intent
import own_objective_policy
import social_reasoning
from session_state import fresh, phase

CHOICE = 'seek-exile:self'
LIFETIME_SECONDS = 10.
_KEY = secrets.token_bytes(32)


def observation(state, stage='select'):
    try:
        value=state['meeting']['terroristSelfVote']
        if (type(state['bridge'].get('terroristSelfVoteGuardVersion')) is not int
                or state['bridge']['terroristSelfVoteGuardVersion'] != 1
                or type(value.get('version')) is not int or value['version'] != 1
                or value.get('available') is not True or value.get('conditionalOnly') is not True
                or value.get('exactProfile') is not True or value.get('settingsVisible') is not True
                or value.get('gameMode') != 'Standard' or value.get('customTeamProfile') != 'known-empty'
                or value.get('bindingVerified') is not True or value.get('stage') != stage
                or any(not native_intent.valid_token(value.get(k)) for k in ('contextToken','taskListToken','controlToken'))
                or type(value.get('expiresAtUnixMs')) is not int
                or not 0 < value['expiresAtUnixMs']-int(time.time()*1000) <= 10000):return None
        return value
    except (KeyError,TypeError,AttributeError):return None


def tasks(state):
    items=state.get('tasks',{}).get('items')
    if not isinstance(items,list) or not 0<len(items)<=128:return None
    result=[]
    for item in items:
        if (not isinstance(item,dict) or type(item.get('instanceId')) is not int
                or item['instanceId']==0 or item.get('complete') is not True
                or not isinstance(item.get('runtimeType'),str) or not item['runtimeType']
                or not isinstance(item.get('taskType'),str) or not item['taskType']):return None
        result.append((item['instanceId'],item['runtimeType'],item['taskType']))
    return tuple(sorted(result)) if len({i[0] for i in result})==len(result) else None


def candidate(state, stage='select'):
    try:
        fresh(state);role=state['role'];player=state['self'];meeting=state['meeting']
        objective=social_reasoning.local_objective(state)
        return (observation(state,stage) is not None and tasks(state) is not None
                and phase(state)=='meeting' and state['game'].get('started') is True
                and role.get('available') is True and role.get('localEligible') is True
                and role.get('roleName')=='Terrorist' and role.get('subRoles')==[]
                and role.get('localPlayerId')==player.get('id')==meeting.get('localPlayerId')
                and type(player.get('id')) is int and player.get('alive') is True
                and player.get('connected') is not False and player.get('disconnected') is not True
                and objective.get('available') is True and objective.get('objectiveResolved') is True
                and objective.get('roleName')=='Terrorist' and objective.get('addOns')==[]
                and objective.get('faction')=='neutral' and own_objective_policy.source_pin_valid()
                and meeting.get('active') is True and meeting.get('localEligible') is True
                and meeting.get('phase')=='NotVoted' and meeting.get('localHasVoted') is False
                and meeting.get('canVote') is True and meeting.get('resultsPublished') is False
                and isinstance(meeting.get('meetingToken'),str) and bool(meeting['meetingToken'])
                and social_reasoning.role_token(state) is not None and native_intent.token(state) is not None)
    except (RuntimeError,ValueError,TypeError,AttributeError,KeyError):return False


def prompt(state):
    if not candidate(state):return {'available':False}
    return {'available':candidate(state),
        'choice':CHOICE,
        'preparation':'Current nonempty observed own task list is complete; native finished-task condition remains conditional.',
        'meaning':'Attempt own normal self-selection and only a fresh properly bound normal confirmation. Native UI may refuse or cancel.',
        'objective':'Ordinary Vote death is not Suicide/Fall, so suicide-win permission is not required for that branch. A self-vote does not guarantee exile, native death processing, or any win. Other native winner conditions remain unknown.',
        'boundary':'Model choice only; no automatic self-vote, direct CastVote, RPC, death helper, other role/vote inference, or fallback after this attempt.'}


def scope(state):
    role=state['role'];meeting=state['meeting'];value=meeting['terroristSelfVote']
    return (own_objective_policy.identity(state),state['self']['id'],role.get('executionContextToken'),
        tuple(role.get(k) for k in ('roleId','roleClass','roundContextToken','localEligible')),
        state['bridge']['stateSession'],native_intent.token(state),meeting['meetingToken'],
        value['contextToken'],value['taskListToken'],value['expiresAtUnixMs'],tasks(state))


class _Use:
    def __init__(self):
        self.lock=threading.RLock();self.token=uuid.uuid4().hex
        self.started=False;self.select_sent=False;self.confirm_sent=False;self.retired=False


@dataclass(frozen=True)
class Decision:
    scope: tuple
    original_sequence: int
    select_control: str
    expires_at: float
    use: object=field(repr=False)
    seal: str=field(repr=False)
    selected: bool=False
    def __deepcopy__(self,memo):return self


def _seal(value):
    data=(value.scope,value.original_sequence,value.select_control,value.expires_at,value.use.token,value.selected)
    return hmac.new(_KEY,json.dumps(data,sort_keys=True,separators=(',',':')).encode(),hashlib.sha256).hexdigest()


def prepare(state):
    if not candidate(state):return None
    value=Decision(scope(state),state['bridge']['stateSequence'],observation(state)['controlToken'],
        time.monotonic()+min(LIFETIME_SECONDS,(observation(state)['expiresAtUnixMs']-time.time()*1000)/1000),_Use(),'')
    return Decision(value.scope,value.original_sequence,value.select_control,value.expires_at,value.use,_seal(value))


def select(value):
    if not authentic(value) or value.selected:raise RuntimeError('original self-vote offer required')
    chosen=Decision(value.scope,value.original_sequence,value.select_control,value.expires_at,value.use,'',True)
    return Decision(chosen.scope,chosen.original_sequence,chosen.select_control,chosen.expires_at,chosen.use,_seal(chosen),True)


def authentic(value):
    try:
        return (type(value) is Decision and type(value.use) is _Use and not value.use.retired
            and hmac.compare_digest(value.seal,_seal(value))
            and 0 < value.expires_at-time.monotonic() <= LIFETIME_SECONDS)
    except (TypeError,ValueError,AttributeError):return False


def valid(value,original,current,stage='select'):
    try:
        shown=observation(current,stage)
        return (authentic(value) and value.selected is True and candidate(current,stage)
            and scope(original)==value.scope==scope(current)
            and original['bridge']['stateSequence']==value.original_sequence
            and current['bridge']['stateSequence']>=value.original_sequence
            and (stage=='select' and not value.use.select_sent and shown['controlToken']==value.select_control
                or stage=='confirm' and value.use.select_sent and not value.use.confirm_sent
                and shown['controlToken']!=value.select_control and shown.get('selectedRequestId')==value.use.token))
    except (TypeError,ValueError,AttributeError,KeyError):return False


def retire(value):
    if type(value) is Decision and type(value.use) is _Use:value.use.retired=True


def dispatch(value,original,current,payload,send):
    stage={'terrorist_self_vote_select':'select','terrorist_self_vote_confirm':'confirm'}.get(payload.get('action'))
    if type(value) is not Decision or type(value.use) is not _Use:raise RuntimeError('sealed self-vote intention required')
    with value.use.lock:
        shown=observation(current,stage)
        if (not valid(value,original,current,stage) or not value.use.started
                or payload.get('requestId')!=value.use.token or payload.get('controlToken')!=shown['controlToken']):
            retire(value);raise RuntimeError('original self-vote stage changed')
        # Consume BEFORE input, including uncertain delivery. Never retry or
        # infer confirmation from a selection ACK.
        if stage=='select':value.use.select_sent=True
        else:value.use.confirm_sent=True
        return send()


def run(original,reader,transport,check,*,decision):
    if type(decision) is not Decision or type(decision.use) is not _Use:raise RuntimeError('sealed self-vote intention required')
    with decision.use.lock:
        if decision.use.started or not authentic(decision):raise RuntimeError('self-vote attempt consumed')
        decision.use.started=True
    try:
        for stage in ('select','confirm'):
            current=reader();check(current)
            if not valid(decision,original,current,stage):
                if stage=='confirm':return {'outcome':'self-selection-outcome-unconfirmed','exile':'UNKNOWN','win':'UNKNOWN'}
                raise RuntimeError('self-vote preparation changed')
            shown=observation(current,stage);port=current['bridge'].get('voteActionPort')
            if type(port) is not int or not 1<=port<=65535:raise RuntimeError('vote endpoint unavailable')
            payload={'action':'terrorist_self_vote_'+stage,'selfVoteVersion':1,
                'requestId':decision.use.token,'contextToken':shown['contextToken'],
                'taskListToken':shown['taskListToken'],'controlToken':shown['controlToken'],
                'meetingToken':original['meeting']['meetingToken'],
                'roleContextToken':original['role']['executionContextToken'],'localPlayerId':original['self']['id'],
                'stateObservedAtUnixMs':current['bridge']['stateObservedAtUnixMs']}
            response=transport(port,native_intent.attach(current,payload))
            if not isinstance(response,dict) or response.get('ok') is not True:
                raise RuntimeError('self-vote stage not acknowledged')
        return {'outcome':'self-vote-input-outcome-unconfirmed','exile':'UNKNOWN','win':'UNKNOWN'}
    finally:retire(decision)
