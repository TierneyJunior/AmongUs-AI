"""No network, model or game required."""
import sys, tempfile, json
from pathlib import Path
from types import SimpleNamespace as NS
from unittest.mock import patch
sys.path.insert(0,str(Path(__file__).resolve().parents[2]/'successor/bot'))
import private_orbit as o
with tempfile.TemporaryDirectory() as folder:
    o.HOME=Path(folder)
    slot='guest-001'
    o.save('crew.json',{slot:'LM Studio | local', 'remember':True,'replay':True})
    orbit=o.Orbit({})
    f=dict(slot=slot,round=1,phase='meeting',events=[])
    orbit.observe(f, NS(role='Crewmate',private_goal='check Admin',debate=None))
    orbit.observe(f, action=(NS(kind='chat',text='</script>skip',target=0),42))
    f['events']=[dict(action=42,outcome='confirmed')]
    orbit.observe(f)
    orbit.finish(o.HOME)
    assert not list(o.HOME.glob('*.html'))
    orbit.end(NS(stats={1:{slot:{'task.confirmed':3,'vote.confirmed':1}}}),1,slot)
    orbit.finish(o.HOME)
    page=(o.HOME/'replay-1.html').read_text('utf8')
    assert '</script>skip' not in page and 'check Admin' in page and 'skip' in page
    assert orbit.rematch_counts(1,slot)==(3,0,1)
    new=o.Orbit({})
    assert new.saved_round(slot)==('',(3,0,1))
    assert new.saved_round('guest-002') is None
    with patch.dict(new.cfg,remember=False):
        assert new.saved_round(slot) is None
    def request(actor):
        mem=NS(data=b'',owner=NS(scope=NS(actor=actor+'-abc-1',round='2-1')))
        msgs=[dict(role='system',content='test')]
        response=new.route(NS(memory=mem),msgs,{'properties':{'reply':{}}},12,.3,lambda:2.)
        return msgs[0]['content'],response
    with patch.object(o,'local_ids',return_value={'local'}),patch.object(o,'studio',return_value={'choices':[{'message':{'content':'{"reply":"ok"}'}}]}):
        msg,res=request(slot)
        assert res=={'reply':'ok'}
        # A lobby question reads the seat's record explicitly. Ordinary
        # inference must be identical with or without the persisted history.
        with patch.object(new,'history',{}):
            assert new.saved_round(slot) is None
            assert request(slot)==(msg,res)
        other,result=request('guest-002')
        assert '[3, 0, 1]' not in other and result is None
    print('Passed: opt-in, completed rounds, HTML escaping, persisted counters, seat isolation and simulated local provider.')
