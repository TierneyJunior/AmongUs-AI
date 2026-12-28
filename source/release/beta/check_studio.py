"""Offline tests with fake providers. Never contacts an API or reads credentials."""
from pathlib import Path
from types import SimpleNamespace as NS
from unittest.mock import patch
import json,sys,tempfile
sys.path.insert(0,str(Path(__file__).resolve().parents[2]/'successor/bot'))
import private_studio as studio
import private_orbit as orbit
from private_cinema import render

schema=dict(type='object',properties={'reply':dict(type='string',maxLength=18)},required=['reply'])
assert not studio.valid({'reply':42},schema)
assert not studio.valid({'reply':'a'*19},schema)
assert not studio.valid({'reply':'yes','extra':'no'},schema)
assert not studio.valid({},schema)
with tempfile.TemporaryDirectory() as folder:
    orbit.HOME=Path(folder)
    slot='guest-001'
    orbit.save('crew.json',dict(styles={slot:'Scout'},replay=True,remember=True))
    obj=orbit.Orbit({})
    def call(seat=slot):
        mem=NS(data=b'',owner=NS(scope=NS(actor=seat+'-abc-1',round='2-1')))
        msgs=[dict(role='system',content='play'),dict(role='user',content='where?')]
        data=obj.route(NS(memory=mem),msgs,schema,20,.2,lambda:4.)
        return msgs[0]['content'],data
    with patch.object(studio.http.client,'HTTPSConnection') as connection,patch.object(studio,'arm',return_value=None):
        assert call()[1] is None and not connection.called
        assert 'bold' in call()[0] and 'bold' not in call('guest-002')[0]
        studio.LIMIT=5
        for provider,(host,path) in studio.ENDPOINTS.items():
            studio.KEYS[provider,'sample']='dummy'
            orbit.SESSION_ROUTES[slot]=provider+' | sample'
            client=connection.return_value
            res=client.getresponse.return_value
            res.status=200
            response={'reply':'ok'}
            res.read.return_value=json.dumps(dict(content=[dict(type='text',text=json.dumps(response))],
                choices=[dict(message=dict(content=json.dumps(response)))])).encode()
            assert call()[1]==response
            assert connection.call_args.args[0]==host and client.request.call_args.args[1]==path
            body=json.loads(client.request.call_args.args[2])
            assert body['model']=='sample' and 'dummy' not in str(body)
            assert ('system' in body)==(provider=='Claude')
        assert call()[1] is None and connection.call_count==5
        assert call('guest-002')[1] is None and connection.call_count==5
        assert 'dummy' not in (orbit.HOME/'crew.json').read_text()
    studio.WATCH=True
    f=dict(slot=slot,round=2,phase='playing',events=[])
    book=NS(room='Admin',trust={1:1.2},suspicions={2:2},rooms=[(10,'Admin')],memory=NS(events=[(12,'lights')]))
    player=NS(private_goal='check Admin',v=dict(x=5,y=-9),book=book,debate=NS(names={1:'Blue',2:'Pink'}))
    obj.observe(f,player)
    assert 'Pink' in studio.SNAP[slot][7] and 'Blue' in studio.SNAP[slot][8]
    assert obj.tracks[2][slot][0][1:]==[5,-9,0]
    obj.end(NS(stats={}),2,slot)
    obj.finish(orbit.HOME)
    assert 'const coarse=false' in (orbit.HOME/'replay-2.html').read_text('utf8')
    assert 'const coarse=true' in render(orbit.VIEW,[[1,slot,'Room','Admin']],{})
    f['round'] = 3
    player.v.update(x=30, y=26, field=dict(map=7, skeld=False, provider='LevelImposter',
                    places=[dict(id=65,name='Station1',x=30,y=26)],cue={'question':'PRIVATE TEST CUE'}))
    obj.observe(f,player)
    obj.end(NS(stats={}),3,slot)
    obj.finish(orbit.HOME)
    replay = (orbit.HOME/'replay-3.html').read_text('utf8')
    assert 'skeld=false' in replay and 'ship="LevelImposter"' in replay
    assert 'Station 1' in replay and 'PRIVATE TEST CUE' not in replay and 'Lower Engine' not in replay
print('Passed: 5 provider requests (simulated), consent defaults, seat isolation, cap, schema, style, beliefs, replay sampling and legacy rendering.')
