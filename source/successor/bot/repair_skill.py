"""Exclusive normal-UI sabotage repair skill. Queued input is never all-clear."""
from __future__ import annotations
import copy
import math
import time
import uuid
from bridge_compatibility import require_bridge
from execution_freshness import read_fresh_state
from map_profiles import require_profile
import sabotage_awareness
from session_io import SkillCancelled

SYSTEMS={'electrical':'Electrical','reactor':'Reactor','oxygen':'LifeSupp','comms':'Comms'}
PRIORITY={'reactor':0,'oxygen':1,'electrical':2,'comms':3}


def active(state,system):
    facts=sabotage_awareness.summarize(state)
    for item in facts['systems']:
        if item['key']==SYSTEMS.get(system):return item['active'] if item['status']=='observed' else None
    return None


def contract(state):
    bridge=state.get('bridge');value=state.get('repair')
    if not isinstance(bridge,dict) or not isinstance(value,dict):return None
    if type(bridge.get('repairActionGuardVersion')) is not int or bridge['repairActionGuardVersion']!=1:return None
    if type(value.get('version')) is not int or value['version']!=1 or value.get('scope')!='stock-skeld-normal-ui':return None
    return value


def targets(state):
    value=contract(state)
    if value is None:return []
    result=[]
    items=value.get('targets')
    if not isinstance(items,list):return []
    for target in items:
        if not isinstance(target,dict) or not isinstance(target.get('system'),str) or target['system'] not in SYSTEMS:continue
        if active(state,target['system']) is not True:continue
        if any(type(target.get(key)) is not int for key in ('consoleId','taskInstanceId')):continue
        if any(type(target.get(key)) not in (int,float) or not math.isfinite(target[key]) for key in ('x','y','distance','usableDistance')):continue
        if not 0<target['usableDistance']<=10 or not isinstance(target.get('contextToken'),str):continue
        try:uuid.UUID(hex=target['contextToken'])
        except (ValueError,AttributeError):continue
        if len(target['contextToken'])!=32:continue
        result.append(copy.deepcopy(target))
    return sorted(result,key=lambda t:(PRIORITY[t['system']],t['distance'],t['consoleId']))


def attempt_key(state,target):
    return ((state.get('bridge') or {}).get('stateSession'),(state.get('role') or {}).get('executionContextToken'),
            target['system'],target['taskInstanceId'],target['consoleId'])


def next_input(system,feedback,memory):
    """Pure normal-UI policy, shared by production worker and fixture replays."""
    if not isinstance(feedback,dict):return None
    if feedback.get('status') in ('closing','unsupported-panel'):return None
    if system=='electrical':
        states=feedback.get('lampStates')
        if not isinstance(states,list) or len(states)!=5 or any(x not in ('on','off') for x in states):return None
        attempted=memory.setdefault('lamps',set())
        for i,value in enumerate(states):
            if value=='on':attempted.discard(i)
        for i,value in enumerate(states):
            if value=='off' and i not in attempted:
                attempted.add(i);return {'action':'flip_lamp','index':i}
    elif system=='oxygen':
        code,entry=feedback.get('code'),feedback.get('entry')
        if not isinstance(code,str) or len(code)!=5 or any(c not in '0123456789' for c in code):return None
        if not isinstance(entry,str) or any(c not in '0123456789' for c in entry) or not code.startswith(entry):return None
        original=memory.setdefault('code',code)
        if original!=code:raise RuntimeError('displayed oxygen code changed')
        if entry==code:
            if not memory.get('entered'):memory['entered']=True;return {'action':'enter','code':code,'expectedEntry':entry}
        elif entry not in memory.setdefault('digit_entries',set()):
            memory['digit_entries'].add(entry)
            return {'action':'digit','index':int(code[len(entry)]),'code':code,'expectedEntry':entry}
    elif system=='reactor':
        if feedback.get('held') is False and not memory.get('hold_started'):
            memory['hold_started']=True;return {'action':'begin_hold'}
    elif system=='comms':
        if feedback.get('status')!='dial' or feedback.get('engaged') is not False:return None
        low,high=feedback.get('minimum'),feedback.get('maximum')
        if any(type(v) not in (int,float) or not math.isfinite(v) for v in (low,high)) or not 0<high-low<=720:return None
        # Physical degrees from the observed range, not a normalized/hidden target.
        step=memory.get('dial_step',0)
        if step>64:return None
        red=feedback.get('red')
        if isinstance(red,list) and len(red)==4 and all(type(x) in (int,float) and math.isfinite(x) for x in red):
            brightness=sum(red[:3]);baseline=memory.setdefault('red_baseline',brightness)
            if brightness<baseline-.05 and memory.get('dwell',0)<4:
                memory['dwell']=memory.get('dwell',0)+1;return None
        memory['dwell']=0;memory['dial_step']=step+1
        return {'action':'dial','value':low+(high-low)*step/64}
    return None


class RepairRuntime:
    def __init__(self,reader,transport,check,initial,target,profile,*,clock=time.monotonic,sleep=time.sleep,role_payload=None):
        import technician_repair
        if role_payload is None and technician_repair.applies(initial):
            raise RuntimeError("Technician requires its deliberate repair goal")
        self.role_payload=role_payload
        self.reader,self.transport,self.check=reader,transport,check
        self.initial=copy.deepcopy(initial);self.target=copy.deepcopy(target);self.profile=profile
        self.system=target['system'];self.open_request=None;self.panel_key=None
        self.clock,self.sleep=clock,sleep;self.memory={};self.last_heartbeat=0.

    def read(self):
        self.check();state=self.reader();self.check(state)
        import technician_repair
        if self.role_payload is None and technician_repair.applies(state):
            raise RuntimeError("Technician requires its deliberate repair goal")
        require_bridge(state,'repairs');require_profile(state,self.profile)
        if contract(state) is None:raise RuntimeError('repair telemetry unavailable')
        return state

    def pause(self,seconds):
        end=self.clock()+seconds
        while self.clock()<end:
            self.check()
            # A check or scheduler delay can exhaust this same pause deadline.
            remaining=end-self.clock()
            if remaining<=0:break
            self.sleep(min(.03,remaining))

    def owned(self,state):
        value=(contract(state) or {}).get('owned')
        if not isinstance(value,dict) or value.get('openRequestId')!=self.open_request or value.get('system')!=self.system:return None
        key=value.get('panelKey');token=value.get('contextToken')
        if not isinstance(key,str) or not isinstance(token,str):return None
        if self.panel_key is not None and key!=self.panel_key:return None
        self.panel_key=key
        return value

    def send(self,state,action,**extra):
        fresh=read_fresh_state(state,self.read)
        self.check(fresh)
        payload={'action':action,'system':self.system,'requestId':uuid.uuid4().hex}
        if action=='open':
            chosen=next((t for t in targets(fresh) if t['consoleId']==self.target['consoleId']
                and t['taskInstanceId']==self.target['taskInstanceId'] and t['system']==self.system),None)
            if chosen is None or chosen['contextToken']!=self.target['contextToken'] or not chosen.get('canUse') or not chosen.get('hudTarget'):
                raise RuntimeError('original repair console is not current native Use target')
            payload.update(consoleId=chosen['consoleId'],contextToken=self.target['contextToken'])
            self.open_request=payload['requestId']
        else:
            owned=self.owned(fresh)
            if owned is None:raise RuntimeError('original repair panel is no longer owned')
            payload.update(contextToken=owned['contextToken'],openRequestId=self.open_request)
        payload.update(extra)
        if self.role_payload is not None:payload=self.role_payload(self.initial,fresh,payload)
        port=(fresh.get('bridge') or {}).get('repairActionPort')
        if type(port) is not int or not 1<=port<=65535:raise RuntimeError('repair endpoint unavailable')
        self.transport(port,payload) # Queued is not execution/completion.
        deadline=self.clock()+1.5
        while self.clock()<deadline:
            observed=self.read();value=contract(observed)
            if value.get('lastRequestId')==payload['requestId']:
                result=value.get('lastResult')
                if action=='heartbeat' and result=='heartbeat-renewed':self.last_heartbeat=self.clock()
                return observed,result
            self.pause(.03)
        raise RuntimeError('repair input outcome unconfirmed')

    def cleanup(self):
        state=self.read()
        if self.owned(state) is None:return {'outcome':'no-owned-repair-panel'}
        _,result=self.send(state,'close')
        return {'outcome':result,'system':self.system}

    def run(self,navigator):
        state=self.read()
        if active(state,self.system) is False:return {'outcome':'global-clear-observed','system':self.system}
        sx,sy=float(state['self']['x']),float(state['self']['y'])
        tx,ty=self.target['x'],self.target['y'];angle=math.atan2(sy-ty,sx-tx)
        radius=min(.65,self.target['usableDistance']*.7)
        opened=False
        for offset in (0,math.pi/4,-math.pi/4,math.pi/2,-math.pi/2,math.pi):
            self.check()
            state=self.read()
            if active(state,self.system) is not True:return {'outcome':'global-clear-observed' if active(state,self.system) is False else 'alert-unknown','system':self.system}
            current=next((t for t in targets(state) if t['consoleId']==self.target['consoleId'] and t['taskInstanceId']==self.target['taskInstanceId']),None)
            if current is None:raise RuntimeError('original repair task/console unavailable')
            if not current.get('canUse') or not current.get('hudTarget'):
                try:navigator._navigate_world_target((tx+radius*math.cos(angle+offset),ty+radius*math.sin(angle+offset)),f'repair:{self.system}',pass_through=False)
                except RuntimeError:continue
                state=self.read()
                current=next((t for t in targets(state) if t['consoleId']==self.target['consoleId'] and t['taskInstanceId']==self.target['taskInstanceId']),None)
                if current is None or not current.get('canUse') or not current.get('hudTarget'):continue
            state,result=self.send(state,'open')
            if result=='native-use-target-mismatch':continue # Confirmed no callback occurred.
            if result!='panel-open-observed' or self.owned(state) is None:return {'outcome':'open-unconfirmed','system':self.system}
            opened=True;break
        if not opened:return {'outcome':'console-not-reached','system':self.system}
        deadline=self.clock()+(90 if self.system=='reactor' else 40)
        while self.clock()<deadline:
            state=self.read();is_active=active(state,self.system)
            if is_active is False:return {'outcome':'global-clear-observed','system':self.system}
            if is_active is None:return {'outcome':'alert-unknown','system':self.system}
            if self.owned(state) is None:return {'outcome':'panel-closed-global-still-active','system':self.system}
            if self.clock()-self.last_heartbeat>=.8:
                state,result=self.send(state,'heartbeat')
                if result!='heartbeat-renewed':return {'outcome':'ownership-unconfirmed','system':self.system}
            command=next_input(self.system,(contract(state) or {}).get('feedback'),self.memory)
            if command:
                action=command.pop('action');state,result=self.send(state,action,**command)
                if result!='ui-input-dispatched-unconfirmed':return {'outcome':result,'system':self.system}
            self.pause(.35 if self.system=='comms' else .12)
        return {'outcome':'waiting-for-partner' if self.system=='reactor' else 'repair-unconfirmed','system':self.system}
