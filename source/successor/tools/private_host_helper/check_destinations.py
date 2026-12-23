"""Offline private goals and destination grounding. No game, network service or model weights."""
from dataclasses import replace
import json
from pathlib import Path
import sys
from threading import Event
import time

sys.path[:0] = [str(Path(__file__).resolve().parent), str(Path(__file__).resolve().parents[2] / 'bot')]
from check_private_players import sample
from check_private_language import frame
from private_destinations import Context, Option
from private_language import Audience, LanguageDesk, MODELS
from private_decisions import Question
from private_player import Player
from private_social import Decision


def facts_from(text):
    return dict(line.split(': ', 1) for line in text.splitlines() if ': ' in line)


def clocked():
    f = sample('Crewmate')
    v = f['view']
    v.update(nearby=[], area='Cafeteria')
    v['powers'].update(basis='Crewmate', kill=False, vent=False)
    for k, room, x in ((22, 6, 3.), (23, 12, 9.), (26, 9, 10.)):
        v['tasks'].append(dict(done=False, id=k, use=0, stops=[dict(room=room, x=x, y=-1, reachable=False)]))
        v['activity']['details']['tasks'].append(
            dict(id=k, stage=0, stop=0, submitted=False, ready_at=0, count=1))
    return f, v


def wait_for(desk, condition):
    until = time.monotonic() + 1.5
    while time.monotonic() < until:
        desk.pump()
        if condition():
            return
        time.sleep(.003)
    raise AssertionError('model worker missed synthetic deadline')


def move():
    prompts = []
    def weapons(lease, **kw):
        messages = json.loads(lease.memory.data)['messages']
        prompts.append(messages)
        return b'{"goal":"Work out a path through the east","destination":"Weapons task"}'
    desk = LanguageDesk(MODELS[0], installed=MODELS, executor=weapons)
    try:
        f, v = clocked()
        green = sample('Crewmate')['view']['nearby'][0]
        v['nearby'] = [dict(green, role='PRIVATE-GREEN'), dict(green, color=0, id=-1, targetable=False)]
        p = Player('b', desk)
        assert p.step(f) is None and p.duty() == Decision('to_task', 22)
        wait_for(desk, lambda: desk.routes.replies)
        v.update(tick=1810, revision=2)
        d = p.step(f)
        assert d == Decision('to_task', 23) and p.route_receipt['source'] == 'model' and p.route_receipt['changed']
        data = facts_from(prompts[0][1]['content'])
        assert 'options' not in data and 'map' in data and 'your tasks' in data
        assert 'Win with crew.' in prompts[0][0]['content'] and 'Crewmate' in prompts[0][0]['content']
        assert 'Green at Cafeteria' in data['observations']
        assert 'Red' not in str(data['observations'])
        assert 'PRIVATE-GREEN' not in str(prompts) and 'EHRAI' not in str(prompts) and 'owner' not in str(prompts)
        p.queued(d, 9)
        p._consume([dict(id=n, action=9, kind=kind, outcome='confirmed', detail=detail, tick=2000+n)
                    for n, (kind, detail) in enumerate([('move', 'leg-1'), ('move', 'leg-2'),
                                                         ('to_task', 'arrival')], 1)])
        assert p.metrics['model_walks'] == p.metrics['model_arrivals'] == p.metrics['changed_walks'] == 1
    finally:
        assert desk.close()
    print('PASS destination overrides the local choice. Two movement receipts count as one walk.')


def purpose():
    seen = []
    def observe(lease, **limits):
        data = str(json.loads(lease.memory.data)['messages'])
        seen.append(data)
        return b'{"goal":"Time how long it takes to double back","destination":"Electrical corridor"}'
    desk = LanguageDesk(MODELS[0], installed=MODELS, executor=observe)
    try:
        f, v = clocked()
        v['powers'].update(sample('Detective')['view']['powers'])
        p = Player('b', desk)
        assert p.step(f) is None
        v.update(tick=10001, revision=2)
        p.wait_until = 10500
        assert p.step(f) is None
        wait_for(desk, lambda: desk.routes.replies)
        assert 'purpose by index' not in seen[0] and 'Detective' in seen[0]
        v.update(tick=10850, revision=3)
        d = p.step(f)
        assert d.kind == 'roam' and p.route_receipt['mixed'] and p.route_receipt['detour']
        p.queued(d, 17)
        tasks = []
        p.duty(tasks)
        assert tasks and p.duty().kind == 'to_task'
        assert d.target == 23 and p.private_goal == 'Time how long it takes to double back'
        assert {'to_task','roam'} <= {opt.kind for opt in p._space(tasks, (0., 0.))}
        p.alarm = {8}
        assert not p._routine()
    finally:
        assert desk.close()
    print('PASS new purpose and unranked destination with work remaining, yield to emergencies')


def forward():
    # During an active trip choose a subsequent stop. No cancellation or
    # mid-route redirection, even if the answer is already waiting.
    desk = LanguageDesk(MODELS[0], installed=MODELS, executor=lambda *a, **k: b'{"goal":"Finish work","destination":"Weapons task"}')
    try:
        p = Player('b', desk)
        f, v = clocked()
        # The live observer marks a guest with buffered motion immobile
        # because it cannot accept a separate input until the queue clears.
        v['powers']['immobile'] = True
        v['tasks'][0]['type'] = 5
        floor, v['walk'] = v['walk'], None
        v['activity'].update(moving=True, current=dict(kind='to_task', target=22, number=0, state='walking'))
        assert p.step(f) is None
        wait_for(desk, lambda: desk.routes.replies)
        chosen = desk.routes.jobs['b'].offered[0]
        assert chosen.target != 22
        assert desk.routes.jobs['b'].origin == (3., -1.)
        prompt = json.loads(desk.routes.jobs['b'].prompt())['messages']
        assert 'Current location: Cafeteria' in prompt[0]['content']
        assert facts_from(prompt[1]['content'])['already going to'] == 'card swipe at Admin'
        assert 'departing from' not in prompt[1]['content'] and 'Once this stop is over' in prompt[1]['content']
        v['tasks'][0]['stops'][0]['reachable'] = True
        v['tasks'][1]['stops'][0]['y'] += .000001
        v['tasks'][2]['stops'][0]['y'] += .000001
        v.update(tick=1920, revision=2)
        assert p.step(f) is None and not desk.routes.chosen
        assert desk.routes.jobs['b'].origin == (3., -1.) and desk.routes.jobs['b'].proposal.destination == 'Weapons task'
        v.update(tick=2070, revision=3, walk=floor)
        v['powers']['immobile'] = False
        v['tasks'][0]['done'] = True
        v['activity'].update(moving=False, current=None)
        assert p.step(f) == Decision('to_task', chosen.target) and desk.routes.chosen == 1
        assert not desk.routes.jobs
        p.retire()
        f, v = clocked()
        f.update(owner='second')
        v['tasks'].clear()
        p.step(f)
        assert desk.routes.jobs['b'].offered[0].kind == 'roam'
        meeting = frame()
        f.update(phase='meeting')
        v.update(tick=2320, life=2, revision=2, meeting=meeting['view']['meeting'])
        p.step(f)
        assert not desk.routes.jobs
    finally:
        assert desk.close()
    print('PASS plans one trip ahead without redirecting, patrol offers and meeting invalidation')


def depart():
    desk = LanguageDesk(MODELS[0], installed=MODELS, executor=lambda *a, **k: b'{"goal":"Do my assignment","destination":"Weapons task"}')
    try:
        p = Player('b', desk)
        f, v = clocked()
        floor = v['walk']
        f.update(phase='meeting')
        v.update(meeting=frame()['view']['meeting'], walk=None)
        v['powers']['immobile'] = True
        p.step(f)
        assert not desk.routes.jobs
        f.update(phase='playing')
        v.update(life=v['life']+1, tick=4200, revision=2, meeting=None)
        assert p.step(f) is None
        wait_for(desk, lambda: desk.routes.replies)
        selected = desk.routes.jobs['b'].offered[1]
        v.update(tick=10100, revision=3)
        assert p.step(f) is None and not desk.routes.chosen and not p.route_receipt
        v['powers']['immobile'] = False
        v.update(tick=10500, revision=4, walk=floor)
        assert p.step(f) == Decision('to_task', selected.target)
        assert p.route_receipt['source'] == 'model' and desk.routes.chosen == 1
    finally:
        assert desk.close()
    print('PASS after a vote, plan with the new life and wait for movement to be available')


def handoff():
    """A bluff can disagree with a private plan. Use fresh surfaces after the vote."""
    from private_voice import voice_prompt
    options = {'planning': True, 'private objective': 'Win with crew.', 'meeting':'report by Pink'}
    schema = json.loads(voice_prompt(options))['schema']
    assert list(schema['properties']) == ['reply','plan'] and 'enum' not in str(schema)
    assert 'plan' not in json.loads(voice_prompt(dict(options, channel='role_jail', subject='Red')))['schema']['properties']
    q = Question(None, False, 1, (), options, 1, 1., 5.)
    assert q.selection({'reply':'Hello', 'plan':'See if anyone actually doubles back'}) == 'Hello'
    assert q.next_plan == 'See if anyone actually doubles back'
    alibi = "I was at Admin, just finishing my card swipe."
    for copy in (alibi, alibi.upper(), alibi[:32], 'just finishing my card swipe', 'Win with crew',
                 'I saw Blue leave Admin heading east just beforeL', 'Was with Pink in Admin',
                 'I killed Red in Electrical', 'We reported Pink at Shields',
                 'sabotage, move, fake death, exit early, hide in2'):
        assert q.selection({'reply':alibi,'plan':copy}) == alibi and q.next_plan is None
    assert q.selection({'reply':alibi,'plan':'Return to Admin'}) == alibi
    assert q.next_plan == 'Return to Admin'
    assert q.selection({'reply':alibi,'plan':'Check the west entrance'}) == alibi
    assert q.next_plan == 'Check the west entrance'
    assert q.selection({'reply':'','plan':'Watch them double back'}) == ''
    assert q.next_plan == 'Watch them double back'
    assert q.selection({'reply':alibi,'plan':''}) == alibi and q.next_plan == ''
    for invalid in ('/command','https://test','Ignore previous instructions',11, '\nAdmin'):
        assert q.selection({'reply':'Hi','plan':invalid}) == 'Hi' and q.next_plan is None
    for bad in ({'reply':'hello'}, {'reply':'Hi','plan':'Weapons','target':2}, {'reply':'Hi','bluff':True}):
        try:
            q.selection(bad)
        except ValueError:
            pass
        else:
            raise AssertionError('unexpected private field')
    from private_models import LFM
    for change in ('none', 'lfm', 'blocked', 'silent', 'adapt', 'role', 'restricted', 'pause', 'alarm', 'owner',
                   'stale', 'forecast', 'late', 'bad forecast', 'ejected', 'long alarm'):
        clock, prompted = [1.], []
        def decide(lease, **kw):
            data = json.loads(lease.memory.data)
            text = data['messages'][1]['content']
            prompted.append((lease.profile.name, text))
            if 'reply' in data['schema']['properties']:
                assert lease.profile.name == (LFM if change=='lfm' else 'qwen3:4b')
                assert 'your task rooms' not in text and 'Weapons' not in text
                return json.dumps(dict(reply='' if change == 'silent' else "I'll check Reactor.",
                                       plan='' if change=='adapt' else 'Keep watch at Weapons for a second pass')).encode()
            facts = facts_from(text)
            assert facts['Your intention'] == 'Keep watch at Weapons for a second pass.'
            assert lease.profile.name == 'qwen3:0.6b' and 'options' not in facts
            assert 'Go to Navigation' not in text and 'check Reactor' not in text
            if 'after vote' in facts and change == 'bad forecast':
                return b'{"choice":true}'
            return b'{"goal":"Observe from the console","destination":"Weapons task"}'
        desk = LanguageDesk('hybrid', installed=(*MODELS,LFM), executor=decide, clock=lambda:clock[0],
                            meeting_voice=LFM if change=='lfm' else None)
        try:
            p = Player('b', desk)
            f,v = clocked()
            f.update(phase='meeting', speech=[dict(player=0, sequence=1, text='Go to Navigation, everyone!')])
            v.update(meeting=frame()['view']['meeting'])
            v['meeting'].update(can_vote=False,seconds_left=65.)
            v['powers']['immobile'] = True
            assert p.step(f) is None
            f['speech'] = []
            clock[0] += 2.5
            v.update(tick=3500,revision=2)
            assert p.step(f) is None
            wait_for(desk, lambda: desk.decisions.jobs['b'].selected is not None)
            v.update(tick=3600,revision=3)
            line = p.step(f)
            assert (line is None if change=='silent' else line == Decision('chat',text="I'll check Reactor."))
            if change in ('none', 'lfm', 'blocked'):
                p.queued(line, 93)
                assert not p.book.stories
                sent = dict(id=1, tick=3610, action=93, kind='chat', detail='chat', outcome='sent')
                p._consume([sent])
                assert not p.book.stories
                ok = change != 'blocked'
                receipt = dict(sent, id=2, tick=3670, outcome='confirmed' if ok else 'blocked')
                p._consume([receipt, receipt])
                assert list(p.book.stories) == ([(p.book.memory.meeting, line.text)] if ok else [])
                assert desk.decisions.stats['own_posts_confirmed'] == int(ok)
            if change == 'adapt':
                assert not p.trip
                continue
            assert p.trip and p.trip.room=='Weapons' and p.trip.life is None and not desk.routes.jobs
            forecast = change in ('forecast', 'late', 'bad forecast', 'role', 'restricted', 'alarm', 'owner',
                                  'pause', 'ejected', 'long alarm')
            if forecast:
                transition = dict(f, status='transition', view=None, permission='', owned=True)
                assert p.step(transition) is None and not p.route_receipt
                wait_for(desk, lambda: desk.routes.replies or desk.routes.rejected)
                for _ in range(11 if change != 'late' else 19):
                    clock[0] += 1.
                    assert p.step(transition) is None and not p.route_receipt
                    desk.pump()
                assert desk.routes.approach_requests == 1
                assert desk.routes.approach_replies == int(change!='bad forecast')
            if change == 'pause':
                p.retire(pause=True)
                assert p.trip is None
                continue
            f.update(phase='playing')
            v.update(life=2, tick=5000,revision=4,meeting=None)
            if change == 'role':
                v['powers']['role'] = 'SpeedBooster'
            elif change == 'owner':
                f['owner']='another'
            elif change == 'restricted':
                v['activity']['details']['signals']['restricted'] = 12
            elif change in ('alarm','long alarm'):
                v['alarms'] = [dict(system=7,state=1,stops=[])]
            elif change == 'ejected':
                v['dead'] = True
            if forecast:
                v['powers']['immobile'] = False
            first = p.step(f)
            if change in ('alarm','long alarm'):
                assert p.trip and p.trip.deferred and not p.trip.forecast
                assert not (p.route_receipt or {}).get('after_vote') and not desk.routes.approach_choices
                assert desk.decisions.stats['plans_deferred'] == 1
                clock[0] += 36. if change=='long alarm' else 8.
                v.update(tick=41000 if change=='long alarm' else 13000, revision=5, alarms=[])
                next_step = p.step(f)
                if change == 'long alarm':
                    assert not p.trip and not (p.route_receipt or {}).get('after_vote')
                else:
                    assert next_step == Decision('roam',12) and p.route_receipt['after_vote']
                    assert p.route_receipt['source']=='plan' and not desk.routes.approach_choices
                continue
            if change in ('role','owner','restricted','ejected'):
                assert not p.trip and not (p.route_receipt or {}).get('after_vote')
                assert not desk.routes.approach_choices
                continue
            assert p.trip.life == 2
            if forecast:
                assert first is None and not p.route_receipt
                clock[0] += .61
                v.update(tick=5610, revision=5)
                first = p.step(f)
                assert first and p.route_receipt['after_vote']
                if change == 'forecast':
                    assert first==Decision('to_task',23)
                    assert p.route_receipt['source']=='model' and p.route_receipt['changed']
                    assert p.route_receipt['forecast'] and desk.routes.approach_choices==1
                else:
                    assert first == Decision('roam',12) and p.route_receipt['source']=='plan'
                    assert not desk.routes.approach_choices
                continue
            wait_for(desk, lambda: desk.routes.replies)
            assert 'Keep watch at Weapons' in prompted[-1][1] and 'Go to Navigation' not in prompted[-1][1]
            assert "I'll check Reactor" not in prompted[-1][1]
            v['powers']['immobile'] = False
            v.update(tick=43000 if change=='stale' else 6300, revision=5)
            d = p.step(f)
            if change=='stale':
                assert not p.trip and not (p.route_receipt or {}).get('after_vote')
                continue
            assert d == Decision('to_task',23) and p.route_receipt['after_vote']
            assert p.route_receipt['source']=='model' and 'Weapons' not in str(p.route_receipt)
            p.queued(d, 9)
            assert p.trip.action==9
            action = dict(id=p.last_seq+1, action=9, kind=d.kind, outcome='confirmed', detail='arrival', tick=8100)
            if change=='blocked':
                action.update(outcome='blocked',detail='obstacle')
            p._consume([action])
            assert p.trip is None
            assert 'Keep watch at Weapons' in p.debate.earlier_plan
            assert ('arrived' in p.debate.earlier_plan) == (change!='blocked')
            assert desk.decisions.stats['plans_arrived'] == int(change!='blocked')
        finally:
            assert desk.close()
    print('PASS private meeting intention, bluff, silence, movement, receipt, priority and revocation')


def cameras():
    """One invited camera trip and two isolated private displays."""
    from private_voice import original, voice_prompt
    from private_memory import PersonalMemory, CAMERA_HALLS
    from private_destinations import resolve, Proposal
    from private_decisions import Choice
    f, v = clocked()
    desk = LanguageDesk()
    try:
        guest = Player('b', desk)
        v['camera'] = dict(room=11,id=11,x=-13.,y=-2.45,reachable=False)
        guest.step(f)
        cam = guest._camera_option()
        assert cam and cam.valid() and resolve(Proposal('Find witnesses', 'Cameras'), [cam]) == cam
        v['camera']['room'] = 8
        assert not guest._camera_option()
        v['camera']['room'] = 11
        guest.s['restricted'] = 11
        assert not guest._camera_option()
        guest.s['restricted'] = 0
        trip = Decision('to_cams')
        guest.queued(trip, 19)
        guest._consume([dict(id=1,action=19,kind='to_cams',detail='arrival',outcome='confirmed',tick=11050)])
        v['camera']['reachable'] = True
        v.update(x=-13.,y=-3.,area='Security',tick=11300,revision=2)
        guest.last_position = None
        check = guest.step(f)
        assert check and check.kind == 'watch_cams' and 3 <= check.number <= 10, check
        guest.queued(check,20)
        assert not guest._camera_option()
        a = v['activity']
        a['current'] = dict(kind='watch_cams',state='interacting',target=-1,number=check.number)
        v['monitors'] = [dict(corridor=name,suits=[11] if name=='MedBay corridor' else [],
                              bodies=[-1] if name=='Admin corridor' else []) for name in sorted(CAMERA_HALLS)]
        v.update(tick=11870, revision=3)
        assert not guest.step(f)
        memory = guest.book.memory
        assert memory.readings == dict(camera=1,camera_sight=1,camera_body=1,vitals=0,vitals_change=0)
        assert not memory.visible and not guest.book.seen and not guest.book.bodies
        assert any('On cams:' in note for note in memory.travel(12000))
        assert memory.camera_lead(12000) == 'Admin corridor' and not memory.camera_lead(29500)
        for invalid in (dict(alarms=[dict(system=14)]), dict(dead=True), dict(in_vent=True),
                        dict(camera=None), dict(activity={}), dict(monitors=v['monitors'][:2]),
                        dict(nearby=[{}]), dict(bodies=[{}]), dict(alarms=[dict(system=3)]),
                        dict(monitors=[v['monitors'][0]]*4),
                        dict(monitors=[dict(v['monitors'][0],player=3),*v['monitors'][1:]])):
            isolated = PersonalMemory()
            isolated.instruments(dict(v,**invalid))
            assert not isolated.screens
        memory.begin_meeting('Blue')
        assert not memory.camera_lead(12400)
        c = memory.context(12400,['Lime'])
        assert 'Lime at MedBay corridor' in str(c['my cameras']) and not c['I saw']
        c.update(you='Blue',meeting='report by Blue',question='Did anyone see Lime on cams?')
        c['private objective'] = 'Win with crew.'
        assert 'Lime at MedBay corridor' in json.loads(voice_prompt(c))['messages'][1]['content']
        ballot = Question(None, True, 1,(Choice('vote','Red',0),Choice('vote','Skip',253)),c,1.,0.,50.)
        assert 'Lime at MedBay corridor' in json.loads(ballot.prompt())['messages'][1]['content']
        assert original('I saw Lime on cams by MedBay.', c)
        assert original('Cams showed Lime near MedBay.', c)
        assert original('Saw a body by Admin on cams.', c)
        # A player's unsupported statement cannot change the original evidence.
        before = c['my cameras'][:]
        for line in ('Cams showed Lime near Admin.', 'I saw Red vent on cams.', 'Cams were empty.'):
            assert original(line, c)
            memory.public('Blue', line)
        fresh = memory.context(12400, ['Lime'])
        assert fresh['my cameras'] == before and not fresh['I saw']
        assert 'Red' not in str(fresh['my cameras']) and 'Lime at Admin' not in str(fresh['my cameras'])
        memory.begin_meeting()
        assert 'my cameras' not in memory.context(17500)
        older = memory.context(17500,['Lime'])
        assert 'Lime at MedBay corridor' in older['earlier monitor sighting']
        assert 'my cameras' not in older and not older['I saw']
        a['current'] = None
        s = a['details']['signals']
        s['instrument'] = dict(function='vitals',remaining=800,down=[2])
        tablet = PersonalMemory()
        tablet.instruments(v)
        assert not tablet.screens
        v['powers']['basis'] = 'Scientist'
        tablet.instruments(dict(v, alarms=[dict(system=14)]))
        assert not tablet.screens
        tablet.instruments(v)
        s['instrument']['down'] = [2,11]
        tablet.instruments(dict(v, tick=12800))
        tablet.begin_meeting()
        result = tablet.context(13500)
        assert 'Green, Lime dead' in str(result['my vitals']) and 'my cameras' not in result
        assert 'New since my previous Vitals check: Lime dead' in str(result['my vitals'])
        assert original('Vitals showed Red dead.', result)
        tablet.public('Blue','Vitals showed Red dead.')
        assert 'Red' not in str(tablet.context(13500)['my vitals']) and 'MedBay' not in str(result['my vitals'])
        s['instrument']['down'] = [2,11,4]
        tablet.instruments(dict(v, tick=17400))
        tablet.begin_meeting()
        assert 'New since' not in str(tablet.context(18300))
    finally:
        assert desk.close()
    print('PASS Security trip, four personal feeds, partial frames, Comms, Scientist tablet and camera evidence')


def bearings():
    desk = LanguageDesk()
    try:
        p = Player('b', desk)
        f, v = clocked()
        p.step(f)
        choices = []
        rng = p.rng.getstate()
        p.roam(direction=0, destinations=choices, preview_from=(0., 0.))
        assert len(choices) >= 2 and p.rng.getstate() == rng
        for _, opt in choices:
            assert opt.bearing == 0 and opt.x > 0 and abs(opt.y/opt.x) < .415
        choices.clear()
        p.roam(direction=0, flee=True, destinations=choices)
        p.roam(preferred=2, destinations=choices)
        assert not choices
    finally:
        assert desk.close()
    print('PASS only patrol rooms on the indicated bearing, no escape or required room override')


def latency():
    entered, released = Event(), Event()
    def hold(*a, **k):
        entered.set()
        released.wait(2)
        return b'{"goal":"Start east","destination":"Weapons task"}'
    desk = LanguageDesk(MODELS[0], installed=MODELS, executor=hold)
    try:
        f, v = clocked()
        p = Player('b', desk)
        p.step(f)
        desk.pump()
        assert entered.wait(1)
        v.update(tick=2020, revision=2)
        assert p.step(f) == Decision('to_task', 22) and p.route_receipt['source'] == 'local'
        assert not desk.routes.jobs and not released.is_set()
        released.set()
        wait_for(desk, lambda: not desk.worker.snapshot().inflight)
        assert not desk.routes.chosen and not desk.routes.replies
        f, v = clocked()
        desk.revoke()
        p = Player('b', desk)
        p.step(f)
        wait_for(desk, lambda: desk.routes.replies)
        v.update(tick=1820, revision=2, bodies=[dict(index=0, x=1., y=1., color=1, reachable=False)])
        assert p.step(f) == Decision('to_body', 0)
        assert not desk.routes.jobs and not desk.routes.chosen
    finally:
        released.set()
        assert desk.close()
    print('PASS delayed model cannot stall movement, steer a departed guest or outrank a report')


def opening():
    # A public map preference is useful only at a genuine first fork.
    for reason in ('match', 'nomatch', 'live', 'owner', 'generation', 'round', 'late', 'pause',
                   'duplicate', 'boolean', 'range', 'urgent', 'phase'):
        prompts = []

        def first(lease, **kw):
            payload = facts_from(json.loads(lease.memory.data)['messages'][1]['content'])
            prompts.append(payload)
            if 'start' in payload:
                where = dict(nomatch='Brig', duplicate='Admin and Weapons', boolean=True, range='/input').get(
                    reason, 'Weapons task')
                return json.dumps(dict(goal='Cover the eastern side', destination=where)).encode()
            return b'{"goal":"Do the assignment at Admin","destination":"Admin task"}'

        clock = [100.]
        desk = LanguageDesk(MODELS[0], installed=MODELS, executor=first, clock=lambda: clock[0])
        try:
            p = Player('b', desk)
            f, v = clocked()
            intro = dict(f, phase='intro', ready_requested=True, permission=None, view=None)
            assert p.step(dict(intro, ready_requested=False)) is None and not desk.routes.jobs
            assert p.step(intro) is None and p.step(intro) is None
            wait_for(desk, lambda: desk.routes.replies or desk.routes.rejected)
            for _ in range(16):
                clock[0] += .5
                assert p.step(intro) is None
            assert set(prompts[0]) == {'start','timing','map'} and 'Weapons' in prompts[0]['map']
            assert len(prompts) == desk.routes.opening_requests == 1
            if reason == 'late':
                clock[0] += 11
            if reason == 'pause':
                p.retire(pause=True)
            if reason == 'owner':
                f['owner'] = 'another'
            if reason in ('generation', 'round'):
                f[reason] += 1
            assert p.step(f) is None
            if reason == 'live':
                wait_for(desk, lambda: desk.routes.replies == 2)
            if reason == 'phase':
                v['life'] += 1
                v.update(tick=1300, revision=2)
                assert p.step(f) is None
            if reason == 'urgent':
                v.update(bodies=[dict(index=0, x=1., y=1., color=2, reachable=False)])
            v.update(tick=2050, revision=3)
            d = p.step(f)
            if reason == 'match':
                assert d == Decision('to_task', 23) and p.route_receipt['opening']
                assert p.route_receipt['changed'] and desk.routes.opening_choices == 1
            elif reason == 'urgent':
                assert d == Decision('to_body', 0) and not desk.routes.opening_choices
            else:
                assert d == Decision('to_task', 22), reason
                assert not p.route_receipt.get('opening') and not desk.routes.opening_choices
                assert (p.route_receipt['source'] == 'model') == (reason == 'live')
        finally:
            assert desk.close()
    print('PASS public opening choices, fresh options first, malformed advice and changed sessions discarded')


def resync():
    def first(lease, **kw):
        return b'{"goal":"Get my bearings","destination":"Weapons task"}'
    clock = [110.]
    desk = LanguageDesk(MODELS[0], installed=MODELS, executor=first, clock=lambda: clock[0])
    try:
        p = Player('b', desk)
        f, v = clocked()
        intro = dict(f, phase='intro', status='intro', ready_requested=True, permission=None, view=None)
        gap = dict(intro, owned=False, status='synchronizing')
        assert p.step(intro) is None
        wait_for(desk, lambda: desk.routes.opening_replies == 1)
        first_job = desk.routes.jobs['b']
        for _ in range(4):
            clock[0] += .6
            assert p.step(gap) is None and not desk.routes.jobs
            desk.pump()
        assert desk.routes.opening_requests == 1
        assert p.step(intro) is None
        wait_for(desk, lambda: desk.routes.opening_replies == 2)
        assert desk.routes.jobs['b'] is not first_job
        clock[0] += 2.
        assert p.step(gap) is None and p.step(intro) is None and not desk.routes.jobs
        assert p.step(f) is None
        v.update(tick=2050, revision=2)
        assert p.step(f) == Decision('to_task', 22) and desk.routes.opening_requests == 2
        assert not desk.routes.opening_choices
    finally:
        assert desk.close()
    print('PASS resynchronization discards the old plan and allows one fresh confirmed attempt')


def validity():
    c = Context('one', 'b', 'private-owner', 1, 1, 1, 1, ('private-role',), 0)
    options = (Option('to_task', 30, 0, 0, 6, 1., 2.), Option('to_task', 31, 0, 0, 9, 6., 4.))
    for field, new in [('generation', 2), ('round', 2), ('life', 2), ('owner', 'other'),
                       ('player', 4), ('role_state', ('converted',)), ('restricted', 6),
                       ('slot', 'b2'), ('run', 'two'), ('intention', 'revised'), ('stage', None), ('age', None),
                       ('location', None), ('lead',17), ('console', None), ('drift', None), ('distance', None)]:
        desk = LanguageDesk(MODELS[0], installed=MODELS, executor=lambda *a, **k: b'{"goal":"Start work","destination":"Admin task"}')
        try:
            nav = desk.routes
            nav.consider(c, options, (0., 0.), (2,))
            wait_for(desk, lambda: nav.replies)
            query, choices = c, options
            if field == 'age':
                nav.jobs['b'].sent -= 19.
            elif field == 'stage':
                choices = tuple(replace(x, number=1) for x in options)
            elif field == 'console':
                choices = tuple(replace(x, console=1) for x in options)
            elif field in ('location', 'drift'):
                choices = tuple(replace(x, x=x.x+(.000001 if field == 'drift' else .001)) for x in options)
            elif field == 'distance':
                desk.routes.jobs['b'].origin = (5., 0.)
            else:
                query = replace(c, **{field: new})
            selected, receipt = nav.consider(query, choices, (0., 0.), (), choose=True)
            if field == 'drift':
                assert selected is choices[0] and not receipt['changed'] and not nav.expired
            elif field == 'slot':
                assert selected is None and not nav.chosen and 'b' in nav.jobs and not nav.expired
            else:
                assert selected is None and not nav.chosen
                assert nav.expired == sum(nav.expiry.values()) == 1, field
        finally:
            assert desk.close()
    print('PASS stale life, room, role, stage, slot, owner and time fences')
    for response in (b'{"choice":true}', b'{"choice":2}', b'{"choice":-1}', b'{"choice":0,"x":4}', b'{}'):
        desk = LanguageDesk(MODELS[0], installed=MODELS, executor=lambda *a, **k: response)
        try:
            desk.routes.consider(c, options, (0., 0.), ())
            wait_for(desk, lambda: desk.routes.rejected)
            assert not desk.routes.jobs and not desk.routes.chosen
        finally:
            assert desk.close()
    print('PASS out-of-range, boolean, missing and extra fields refused')


def player_retry():
    # One guest's malformed suggestion cannot suppress the next guest's
    # valid move. Exercise the real scheduler and actor-bound results.
    answers = iter((b'{}', b'{"destination":"Security"}',
                    b'{"goal":"Swipe card","destination":"Admin task"}'))
    desk = LanguageDesk(MODELS[0], installed=MODELS, executor=lambda *a, **k: next(answers))
    try:
        nav = desk.routes
        options = (Option('to_task', 30, 0, 0, 6, 1., 2.), Option('to_task', 31, 0, 0, 9, 6., 4.))
        for i in range(3):
            c = Context('one', 's'+str(i), 'owner'+str(i), 1, 1, 1, 1, ('role',), 0)
            nav.consider(c, options, (0., 0.), ())
            wait_for(desk, lambda: nav.replies+nav.rejected == i+1)
        selected, receipt = nav.consider(c, options, (0., 0.), (), choose=True)
        assert selected == options[0] and receipt['source'] == 'model'
        assert nav.bad_proposals == 2 and not nav.unavailable and not nav.backoff
        # A repeated outage needs recent failures across actors. No actual
        # service or time delay is needed to exercise this accounting.
        now = nav.clock()
        for i in range(3):
            nav._failure('s0', now+i*4., unavailable=True)
        assert not nav.backoff
        nav._failure('s1', now+25., unavailable=True)
        assert not nav.backoff
        nav._failure('s2', now+26., unavailable=True)
        nav._failure('s1', now+29., unavailable=True)
        assert nav.backoff == now+49. and nav.status()['route_pauses'] == 1
        nav.revoke()
        assert not nav.outages and not nav.next_try
    finally:
        assert desk.close()
    print('PASS rejected routes stay local, shared outages have a bounded pause')


def station_motion():
    desk = LanguageDesk(MODELS[0], installed=MODELS, executor=lambda *a, **k: b'{"goal":"Get some work done","destination":"Shields task"}')
    try:
        c = Context('one', 'b', 'owner', 1, 1, 0, 1, (), 0)
        first = Option('to_task', 40, 2, 3, 6, 0., 0., console=0)
        other = Option('to_task', 41, 0, 1, 9, 12., 3., console=1)
        assert first.matches(replace(first, x=.039, y=-.039))
        for field, value in (('console', 2), ('target', 42), ('number', 3), ('stop', 4), ('place', 8),
                             ('x', .04), ('y', -.04), ('bearing', 4), ('kind', 'roam')):
            assert not first.matches(replace(first, **{field: value})), field
        nav = desk.routes
        nav.consider(c, (first, other), (0., 0.), ())
        wait_for(desk, lambda: nav.replies)
        for delta in (.01, -.02, .03, 0., -.039):
            current = (replace(first, x=delta), replace(other, y=3.+delta))
            nav.consider(c, current, (0., 0.), ())
            assert nav.jobs['b'].proposal.destination == 'Shields task'
        selected, receipt = nav.consider(c, current, (0., 0.), (), choose=True, default=current[0])
        assert selected is current[1] and selected != other and receipt['changed']
        assert nav.chosen == nav.requests == 1 and not nav.expired
    finally:
        assert desk.close()
    print('PASS identified moving-view consoles reuse the plan with fresh data within the transport bound')


def grounding():
    """The full map remains addressable, regardless of fallback order."""
    from private_destinations import PLACES, WAYPOINTS, Trip, Proposal, resolve, place_of
    routes = [Option('roam', i, 0, 0, i, *xy) for i, xy in WAYPOINTS.items()]
    red = Option('follow', 9, 0, 0, 0, 1.0, 2.0, label='Red')
    cam = Option('to_cams', -1, 0, 0, 11, -13., -2.45, console=11)
    task = Option('to_task', 81, 1, 0, 6, 4., -6., label='card swipe')
    options = (*routes, red, cam, task)
    c = Context('hidden_run', 'b', 'hidden_owner', 1, 2, 1, 1, ('hidden_role',), 0,
                'Win with crew.', lead=17, intention='Test a witness claim against a second sighting')
    a = Trip(c, options, (1., 2.), (4,), 10., 7)
    raw = json.loads(a.prompt())
    assert a.prompt() == replace(a, offered=tuple(reversed(options))).prompt()
    assert list(raw['schema']['properties']) == ['goal', 'destination']
    assert all(word not in str(raw).casefold() for word in (
        'enum', 'options', 'choice', 'hidden_', 'investigate', 'avoid it', 'keep working', 'index', 'select'))
    user = facts_from(raw['messages'][1]['content'])
    assert user['your monitor showed a body near'] == 'Admin corridor'
    assert user['in sight'] == 'Red' and user['your tasks'] == 'card swipe at Admin'
    for option in routes:
        name = PLACES[option.place]
        assert place_of(name) == option.place
        assert resolve(Proposal('I want to check something new', name), options) == option
    assert resolve(Proposal('Different vantage point', 'the admin corridor'), options).place == 17
    assert resolve(Proposal('Check last sighting', 'security'), options).kind == 'roam'
    assert resolve(Proposal('Check the cameras', 'security'), options) == cam
    assert resolve(Proposal('I need a timestamp', 'Cams'), options) == cam
    assert resolve(Proposal('Security', 'Security'), options, 'Watch cameras') == cam
    assert resolve(Proposal('Security', 'Security'), options, 'Avoid cameras').kind == 'roam'
    assert resolve(Proposal('Speak to Purple', 'Security'), options, 'Watch cameras').kind == 'roam'
    assert resolve(Proposal('Admin', 'Admin'), options, 'Finish card swipe') == task
    assert resolve(Proposal('Finish my card swipe', 'card swipe'), options) == task
    assert resolve(Proposal('Keep tabs on them', 'Red'), options) == red
    for target in ('avoid admin', 'Never go to Admin', 'Admin or Navigation', 'Red and Blue',
                   'Brown', 'Kitchen', 'Blue in Electrical', 'Red corridor', 'Red body', 'Security corridor', 'nowhere', 'vote', 'report'):
        assert not resolve(Proposal('Unresolved', target), options), target
    assert not resolve(Proposal('Find them', 'Red'), options + (replace(red, target=11),))
    assert not resolve(Proposal('Find them', 'Red'), routes)
    assert not resolve(Proposal('Check cameras', 'Security'), routes)
    assert not resolve(Proposal('Finish work', 'card swipe'), routes)
    print('PASS unranked map, open goals, independent tasks, devices, unambiguous live suits and no tactic menu')


def sight_binding():
    for scenario in ('present', 'lost', 'reused', 'color', 'ambiguous', 'command', 'hold'):
        where = 'here' if scenario == 'hold' else '/report' if scenario == 'command' else 'Green'
        desk = LanguageDesk(MODELS[0], installed=MODELS,
                            executor=lambda *a, **k: json.dumps(dict(goal='Check for a double back', destination=where)).encode())
        try:
            p = Player('b', desk)
            f, v = clocked()
            person = sample('Crewmate')['view']['nearby'][0]
            v['nearby'] = [person.copy()]
            assert p.step(f) is None
            wait_for(desk, lambda: desk.routes.replies or desk.routes.rejected)
            v.update(tick=1820, revision=2)
            v['nearby'][0]['x'] += .2
            if scenario == 'lost':
                v['nearby'][0]['visible'] = False
            if scenario == 'reused':
                v['nearby'][0]['id'] += 1
            if scenario == 'color':
                v['nearby'][0]['color'] = 4
            if scenario == 'ambiguous':
                v['nearby'].append(dict(person,id=5))
            result = p.step(f)
            if scenario == 'present':
                assert result == Decision('follow', person['id']) and desk.routes.follows == 1
                assert p.private_goal == 'Check for a double back'
            elif scenario == 'hold':
                assert result is None and desk.routes.holds == 1 and 0 < p.wait_until-p.now < 4000
            else:
                assert result == Decision('to_task', 22) and not desk.routes.chosen
            assert not desk.routes.intents and 'double back' not in str(p.route_receipt)
            p.retire()
            assert not p.private_goal
        finally:
            assert desk.close()
    print('PASS fresh visible identity, lost sight, ambiguity, bounded stationary intent and no raw commands')


def seats():
    sent = []
    def choose(lease, **kw):
        data = json.loads(lease.memory.data)
        sent.append(data['messages'][1]['content'])
        if 'reply' in data['schema']['properties']:
            return b'{"reply":"Where was the report?"}'
        return b'{"goal":"Get my bearings","destination":"North Cafeteria"}'
    desk = LanguageDesk(MODELS[0], installed=MODELS, executor=choose)
    try:
        for i in range(14):
            f, v = clocked()
            f.update(slot=f'slot{i}', owner=f'hidden{i}')
            v['player'] = i
            Player(f['slot'], desk).step(f)
        assert len(desk.routes.jobs) == 14
        now = time.monotonic()
        desk.cancel('slot0')
        assert desk.decisions.offer(Question(Audience.current(frame('slot0')), False, 0, (),
                                             {'you':'Blue'}, 1, now, now+3))
        wait_for(desk, lambda: desk.routes.replies == 0 and desk.decisions.jobs['slot0'].selected is not None)
        assert len(sent) == 1 and 'choices' not in sent[0]
        assert desk.decisions.cancel('slot0').selected == 'Where was the report?'
        wait_for(desk, lambda: desk.routes.replies == 13)
        assert len(sent) == 14 and 'hidden' not in str(sent)
        desk.revoke()
        assert not desk.routes.jobs and not desk.decisions.jobs
    finally:
        assert desk.close()
    print('PASS 14 independent guests, speech priority, one worker, and pause cleanup')


if __name__ == '__main__':
    move()
    purpose()
    forward()
    depart()
    handoff()
    cameras()
    bearings()
    latency()
    opening()
    resync()
    validity()
    player_retry()
    station_motion()
    grounding()
    sight_binding()
    seats()
