"""Offline dispatch, map isolation and HUD-only intent checks. No game or model is started."""
from pathlib import Path
import sys

sys.path[:0] = [str(Path(__file__).resolve().parents[2] / 'bot'), str(Path(__file__).resolve().parent)]
from check_private_players import sample
from independent_runtime import _instruments, MATCH_MODES, IndependentRuntimeError
from private_destinations import Option, Proposal, resolve
from private_player import Player
from private_language import LanguageDesk
import private_maps as maps


def view(mode, number, provider, *, tasks=False):
    frame = sample('Crewmate')
    v = frame['view']
    p = v['powers']
    p.update(role='Crewmate' if mode == 'Standard' else 'ModePlayer', faction='Crewmate',
             basis='Phantom' if mode in ('Snowdown', 'TheMindGame', 'Deathrace') else 'Crewmate',
             kill=mode in ('SoloPVP', 'FFA', 'BedWars', 'CaptureTheFlag', 'KingOfTheZones', 'DoomTag',
                           'HotPotato'), tasks=tasks, report=mode == 'Standard', vent=False)
    names = ('Observatory', 'Filtration') if provider == 'Submerged' else (
             ('Station1', 'Station2') if provider == 'Custom' else ('Laboratory', 'Office'))
    places = [dict(id=64+i, room=21+i*2, name=name, x=28.+i*6, y=12., radius=1.) for i,name in enumerate(names)]
    v.update(x=19., y=12., area='Hallway', field=dict(map=number, mode=mode, provider=provider,
        skeld=number == 0 and provider == 'Stock', systems=0, places=places, cue=None))
    v['nearby'][0].update(x=19.8, y=12.)
    v['walk'].update(axes=15, speed=2., mapped=True, evacuate=False)
    if tasks:
        v['tasks'] = [dict(id=3, type=24, steps=1, done=False, use=0, stops=[
            dict(id=1, room=21, x=28., y=12., reachable=False)])]
        v['activity']['details']['tasks'] = [dict(id=3, stage=0, count=1, ready_at=0, submitted=False, stop=0)]
    if mode != 'Standard':
        goals = []
        if mode in ('Deathrace', 'RoomRush', 'CaptureTheFlag', 'KingOfTheZones', 'Mingle', 'Quiz'):
            goals = [dict(place=64, need=2 if mode == 'Mingle' else 0, count=-1, answer='4' if mode == 'Quiz' else '')]
        if mode == 'Quiz':
            goals.append(dict(place=65, need=0, count=-1, answer='5'))
        v['field']['cue'] = dict(goals=goals, stop_axes=0, carrier=mode == 'HotPotato',
             target=2 if mode == 'DoomTag' else -1, question='Two plus two?' if mode == 'Quiz' else '',
             selection=1 if mode == 'TheMindGame' else 0 if mode == 'BedWars' else -1)
        if mode == 'Snowdown':
            p['role'] = 'SnowdownPlayer'
            v['field']['cue']['snow'] = dict(balls=2, coins=0, points=0, shop=0, cost=0, capacity=10, interval=5, thrown=0)
    return frame


def validate(v):
    panel = dict(camera=None, monitors=None, field=v['field'])
    return _instruments(dict(instruments=panel, nearby=v['nearby']))['field']


def check():
    desk = LanguageDesk()
    # Two stations plus open floor samples. A fixed eastward preference
    # and a short queue used to make the same small circle indefinitely.
    frame = view('Standard', 7, 'LevelImposter')
    v = frame['view']
    points = [dict(id=64+i, room=0, name='Area'+str(i+1), radius=.7,
                   x=3.5*(i%8-3.5), y=3.5*(i//8-2)) for i in range(36)]
    v['field']['places'] = points
    v.update(x=0., y=0., nearby=[])
    scout = Player('b', desk)
    scout.step(frame)
    scout.task_bias = (1.6, .4)
    scout.s['direction'] = -1
    walked = set()
    for i in range(36):
        step = scout.roam()
        assert step and step.kind == 'roam'
        walked.add(step.target)
        scout.journeys.append(step.target)
        point = points[step.target-64]
        v.update(x=point['x'], y=point['y'])
        scout._remember_arrival(step, i*2000)
    assert len(walked) >= 19, walked
    choices = []
    scout.roam(destinations=choices)
    assert len({o.target for _,o in choices}) == 35
    east = scout.roam(direction=0)
    scout.floor_visits.clear()
    assert scout.roam(direction=0) == east and east
    scout._remember_arrival(step, 74000)
    assert len(scout.floor_visits) == 1
    scout.step(view('Standard', 7, 'LevelImposter') | {'round': frame['round'] + 1})
    assert not scout.floor_visits
    count = 0
    profiles = [(i, 'Stock') for i in range(6)] + [(6, 'Submerged'), (7, 'LevelImposter')]
    profiles.extend((i, 'Custom') for i in (*range(8), 250))
    for number, provider, skeld in ((7, 'Stock', False), (7, 'Submerged', False),
                                    (4, 'LevelImposter', False), (0, 'Custom', True), (0, 'Stock', False)):
        v = view('Standard', number, provider)['view']
        v['field']['skeld'] = skeld
        try:
            validate(v)
        except IndependentRuntimeError:
            continue
        raise AssertionError((number, provider, skeld))
    assert len(MATCH_MODES) == 18
    for mode in sorted(MATCH_MODES):
        for number, provider in profiles:
            player = Player('b', desk)
            task = mode in ('StopAndGo', 'Speedrun', 'HideAndSeek')
            frame = view(mode, number, provider, tasks=task)
            v = frame['view']
            if mode == 'HideAndSeek' or mode == 'Deathrace' or mode == 'Standard':
                v['nearby'] = []
            assert validate(v) == v['field']
            player.step(frame)
            v.update(tick=4000, revision=2)
            d = player.step(frame)
            assert not player.warning, (mode, player.warning)
            if task:
                assert d and d.kind == 'to_task' and d.target == 3, (mode, d)
            if mode in ('DoomTag', 'HotPotato', 'SoloPVP', 'FFA', 'BedWars'):
                assert d and d.kind == 'kill' and d.target == 2, (mode, d)
            if mode in ('Mingle', 'RoomRush', 'Deathrace', 'Quiz', 'NaturalDisasters'):
                assert d and d.kind == 'roam' and d.target in (64,65), (mode, d)
            if mode == 'Snowdown':
                assert d and d.kind == 'follow', d
            if mode == 'Standard' and maps.dynamic(v):
                options = player._space([], (v['x'], v['y']))
                assert {o.target for o in options if o.kind == 'roam'} == {64,65}
                assert not resolve(Proposal('Go to reactor','Reactor'), options)
                name = maps.label(v['field']['places'][0])
                assert resolve(Proposal('Go to ' + name, name), options).target == 64
                assert player.book.room == ('Upper Hallway' if provider == 'Submerged' else 'the hall')
                if provider == 'Submerged':
                    assert maps.current_room(dict(v, y=-38.)) == 'Lower Hallway'
                    assert maps.current_room(dict(v, area='Observatory')) == 'Observatory'
                    assert maps.current_room(dict(v, area='')) == 'the hall'
            if d:
                player.queued(d, 1)
                frame['events'] = [dict(action=1, id=1, kind=d.kind, tick=4020, outcome='planned', detail='')]
                v.update(tick=4100, revision=3)
                player.step(frame)
            frame.update(paused=True, events=[])
            assert player.step(frame) is None
            player.retire()
            count += 1
    print('PASS', count, 'synthetic map/mode dispatch cases, pause and retirement')
    player = Player('b', desk)
    frame = view('KingOfTheZones', 7, 'LevelImposter')
    v = frame['view']
    v.update(area='Laboratory', x=28., y=12.)
    v['nearby'][0].update(x=28.4, y=12., distance=.4)
    v['powers'].update(cooldown=1., range=1.5)
    player.step(frame)
    v.update(tick=4000, revision=2)
    assert not player.step(frame)
    v['nearby'][0].update(x=29., distance=1.)
    v.update(tick=4200, revision=3)
    assert player.step(frame).kind == 'follow'
    v['powers']['cooldown'] = 0.
    v.update(tick=4700, revision=4)
    assert player.step(frame).kind == 'kill'
    player.retire()
    print('PASS King of the Zones holds in contact and resumes chase outside follow distance')
    for number, delay in ((0, 3200), (4, 8200)):
        player = Player('b', desk)
        frame = view('Snowdown', number, 'Stock')
        v = frame['view']
        v['activity']['details']['snow_aim'] = 2
        first = v['tick']
        player.step(frame)
        v.update(tick=first + delay - 1, revision=2)
        d = player.step(frame)
        assert d and d.kind == 'follow', d
        v.update(tick=first + delay, revision=3)
        d = player.step(frame)
        assert d and d.kind == 'vanish' and d.target == 2, d
        player.retire()
    print('PASS Snowdown lets guests move during the starting delay on The Skeld and Airship')
    player = Player('b', desk)
    frame = view('Snowdown', 0, 'Stock')
    v = frame['view']
    v.update(can_sabotage=True)
    v['activity']['details'].update(sabotages=1 << 3)
    v['nearby'][0]['distance'] = .32
    hand = v['field']['cue']['snow']
    player.step(frame)
    def snow_step(tick, action, **stats):
        hand.update(stats)
        assert validate(v) == v['field']
        v.update(tick=tick, revision=v['revision'] + 1)
        d = player.step(frame)
        assert (d.kind if d else None) == action, (action, d)
        return d
    snow_step(4000, 'roam')
    assert snow_step(6100, 'sabotage', coins=8, balls=0).target == 3
    snow_step(6500, 'vanish', shop=1, cost=3)
    snow_step(8200, 'vanish', shop=2, cost=1)
    d = snow_step(10000, 'pet', shop=3, cost=2)
    player.queued(d, 85)
    frame['events'] = [dict(action=85, id=11, kind='pet', tick=10300, outcome='confirmed', detail='pickup-faster')]
    snow_step(10400, None, coins=6)
    assert player.pilot.snow_speed == 1
    snow_step(12400, 'pet')
    assert player.pilot.snow_speed == 1
    snow_step(14800, 'sabotage', coins=0)
    snow_step(22000, 'pet', coins=20, shop=0, cost=0)
    v['nearby'][0]['distance'] = 2.5
    snow_step(23000, 'follow', coins=0, points=1, balls=3)
    v['activity'].update(moving=True, current=dict(kind='follow', target=2, number=0, state='moving'))
    d = snow_step(24000, 'vanish')
    assert d.target == 2
    player.queued(d, 86)
    frame['events'] = [dict(action=86, id=12, kind='vanish', tick=24200, outcome='confirmed', detail='snowball-thrown')]
    snow_step(24300, 'cancel', thrown=1)
    assert 24850 <= player.pilot.snow_space_until <= 25630
    v['activity']['details']['awaiting'] = ['vanish']
    snow_step(26000, None)
    v['activity']['details'].update(awaiting=[], snow_aim=2)
    v['activity'].update(current=None, moving=False)
    v['nearby'][0]['distance'] = .46
    assert snow_step(27100, 'vanish').target == 2
    snow_step(30100, 'sabotage', coins=9)
    snow_step(32100, 'vanish', shop=1, cost=3)
    snow_step(34000, 'pet', shop=2, cost=1)
    assert player.pilot.shop_goal == 2
    for bad in [dict(shop=4), dict(shop=0, cost=1), dict(shop=1, cost=0), dict(coins=21),
                dict(balls=-1), dict(points=True), dict(interval=31), dict(capacity=21),
                dict(thrown=-1), dict(thrown=65536), dict(thrown=True)]:
        v['field']['cue']['snow'] = dict(hand, **bad)
        try:
            validate(v)
        except IndependentRuntimeError:
            pass
        else:
            raise AssertionError('invalid hand ' + str(bad))
    player.retire()
    print('PASS Snowdown spacing, shop, upgrades, score, throw, pending and malformed displays')
    for danger in (-1, 0, 3, 4, 5):
        player = Player('b', desk)
        frame = view('HideAndSeek', 2, 'Stock', tasks=True)
        v = frame['view']
        v['field']['cue']['selection'] = danger
        if danger == 4:
            v['nearby'] = []
        assert validate(v) == v['field']
        player.step(frame)
        v.update(tick=4000, revision=2)
        action = player.step(frame)
        assert action and action.kind == ('to_task' if danger in (0, 3) else 'roam'), (danger, action)
        player.retire()
    print('PASS hiders work near safe players, move on a hot meter and never need a hidden target')
    for grace, near, pets in ((True, False, True), (False, False, True), (False, True, True),
                              (False, True, False)):
        player = Player('b', desk)
        frame = view('BedWars', 2, 'Stock')
        v = frame['view']
        v.update(x=28. if near else 18., nearby=[])
        v['field']['places'][0].update(id=116, name='Bed10', radius=.53)
        v['field']['cue'].update(selection=int(grace), goals=[dict(place=116, need=0, count=-1, answer='')])
        v['activity']['details']['signals'].update(pet_skill=True, pet_attack=False)
        v['powers']['pet'] = pets
        assert validate(v) == v['field']
        player.step(frame)
        v.update(tick=4000, revision=2)
        action = player.step(frame)
        if grace or near and not pets:
            assert not action, action
        elif near:
            assert action and action.kind == 'pet', action
            v.update(tick=4300, revision=3)
            assert not player.step(frame)
        else:
            assert action and action.kind == 'roam' and action.target == 116, action
        player.retire()
    print('PASS Bed Wars respects grace and disabled pets, travels and stays to break a bed')
    player = Player('b', desk)
    frame = view('BedWars', 2, 'Stock')
    v = frame['view']
    v.update(nearby=[], x=21., y=-23.)
    places = v['field']['places']
    places[0].update(id=116, name='Bed10', x=3.32, y=-21.65, radius=.53)
    places[1].update(x=23., y=-23.)
    v['field']['cue'].update(selection=2, goals=[])
    assert validate(v) == v['field']
    player.step(frame)
    v.update(tick=4000, revision=2)
    player.pilot.searched[65] = 3400
    action = player.step(frame)
    assert action and action.kind == 'roam' and action.target == 116, action
    player.retire()
    print('PASS Bed Wars checks distant unvisited sites after sudden death without a visible rival')
    for attempted, blocked, arrived in ((False, False, False), (True, False, False),
                                        (True, True, False), (True, False, True)):
        player = Player('b', desk)
        frame = view('BedWars', 2, 'Stock')
        v = frame['view']
        v.update(nearby=[], area='Laboratory', x=40.4 if arrived else 24., y=-6.75)
        places = v['field']['places']
        places[0].update(id=118, name='Bed0', x=31.43, y=-7.53, radius=.53)
        places[1].update(id=112, name='Start0', x=40.41, y=-6.73, radius=.56)
        v['field']['cue']['goals'] = [dict(place=118, need=0, count=-1, answer='')]
        assert validate(v) == v['field']
        player.step(frame)
        v.update(tick=4000, revision=2)
        if attempted:
            player.pilot.checked_sites[118] = 3300
        if blocked:
            player.pilot.search_attempts[112] = 12000
        action = player.step(frame)
        expect = 112 if attempted and not blocked and not arrived else 118
        assert action and action.kind == 'roam' and action.target == expect, (action, expect)
        assert (112 in player.pilot.searched) == arrived
        player.retire()
    print('PASS Bed Wars searches unseen spawn corners after beds, respects blocked paths and actual arrivals')
    from private_player import Decision
    for blocked in (True, False):
        player = Player('b', desk)
        frame = view('BedWars', 4, 'Stock')
        v = frame['view']
        v.update(nearby=[], area='Hallway', x=-9., y=-4.)
        places = v['field']['places']
        places[0].update(id=117, name='Bed5', x=6.04, y=-10.45, radius=.53)
        places[1].update(id=111, name='Start5', x=10.29, y=-16.15, room=21, radius=.56)
        places.append(dict(id=64, room=21, name='Security', x=6., y=-11., radius=1.))
        v['field']['cue']['goals'] = [dict(place=117, need=0, count=-1, answer='')]
        assert validate(v) == v['field']
        player.step(frame)
        v.update(tick=4000, revision=2)
        for tick in (3600, 3750, 3900):
            player.pilot.route_feedback(tick, 'blocked', 'no-floor-route')
        assert player.step(frame) is None
        v.update(tick=4700, revision=3)
        player.retry[Decision('roam', 117)] = 5500
        if blocked:
            player.failures[Decision('roam', 111)] = 1
        action = player.step(frame)
        expected = 64 if blocked else 111
        assert action and (action.kind, action.target) == ('roam', expected), action
        if not blocked:
            v.update(tick=5900, revision=4)
            v['activity']['current'] = dict(kind='roam', target=111, state='walking', number=0)
            assert not player.step(frame)
        player.retire()
    print('PASS a blocked bed leads to a different search, with a room approach for hard corners')
    player = Player('b', desk)
    frame = view('Snowdown', 4, 'Stock')
    v = frame['view']
    v.update(nearby=[])
    v['field']['places'].extend(dict(id=i, room=i, name='Room'+str(i),
        x=25., y=float(i-60), radius=.7) for i in range(66, 73))
    player.step(frame)
    v.update(tick=4000, revision=2)
    for i in range(3):
        d = player.step(frame)
        assert d and d.kind == 'roam'
        player.queued(d, i+1)
        v.update(tick=v['tick']+130, revision=i+3)
        frame['events'] = [dict(action=i+1, id=i+1, kind=d.kind, tick=v['tick'],
                                outcome='blocked', detail='no-floor-route')]
    assert player.step(frame) is None
    assert player.pilot.travel(player, flee=True)
    player.pilot.route_feedback(v['tick'], 'confirmed', 'path-10')
    assert player.pilot.travel(player)
    player.retire()
    print('PASS repeated dead ends briefly defer idle searches without delaying escape')
    waits = []
    for i in range(8):
        player = Player('b', desk)
        frame = view('Mingle', 4, 'Stock')
        v = frame['view']
        v.update(nearby=[])
        cue = v['field']['cue']
        cue['selection'] = 12
        player.step(frame)
        player.rng.seed(1024+i)
        v.update(tick=4000, revision=2)
        assert not player.step(frame)
        waits.append(player.pilot.read_by - player.now)
        cue['selection'] = 2
        v.update(tick=4050, revision=3)
        assert player.step(frame).target == 64
        player.retire()
    assert len(set(waits)) > 1 and min(waits) >= 80 and max(waits) <= 420
    print('PASS Mingle reading time varies per guest and yields to a short clock')
    for budget in (0, 3):
        player = Player('b', desk)
        frame = view('TheMindGame', 1, 'Stock')
        v = frame['view']
        v['nearby'] = []
        v['powers']['ability_ready'] = True
        cue = v['field']['cue']
        cue.update(selection=0, mind=dict(kind='bid', budget=budget, lot=10))
        assert validate(v) == v['field']
        player.step(frame)
        v.update(tick=4000, revision=2)
        assert not player.step(frame)  # Still within the intro button delay.
        v.update(tick=4500, revision=3)
        action = player.step(frame)
        if budget:
            assert action and action.kind == 'vanish', action
        else:
            assert not action
        v.update(tick=6000, revision=4)
        assert not player.step(frame)
        cue['selection'] = budget + 1
        try:
            validate(v)
        except IndependentRuntimeError:
            pass
        else:
            raise AssertionError('bid over budget accepted')
        cue.update(selection=-1, mind=dict(kind='shop', budget=-1, lot=0))
        v.update(tick=8000, revision=5)
        assert validate(v) == v['field'] and not player.step(frame)
        frame['phase'] = 'meeting'
        own, other = v['player'], (v['player'] + 1) % 15
        v['activity']['details']['codes'] = ['case-full' if budget else 'case-empty']
        v.update(tick=9200, revision=6, meeting=dict(can_vote=True, own_vote=False, ballot_phase=1, seconds_left=2,
            players=[dict(id=i, dead=False, disconnected=False) for i in (own, other)]))
        assert not player.step(frame)
        v['meeting']['ballot_phase'] = 2
        v.update(tick=9300, revision=7)
        d = player.step(frame)
        assert d and d.kind == 'vote' and d.target == (own if budget else other), d
        v['meeting']['own_vote'] = True
        v.update(tick=9500, revision=8)
        assert not player.step(frame)
        previous = v['meeting']
        previous.update(own_vote=False, seconds_left=25)
        frame['phase'] = 'playing'
        v.update(tick=22000, revision=9, meeting=None)
        v['activity']['details']['codes'] = []
        player.step(frame)
        assert not player.pilot.cast_at and player.pilot.case is None
        frame['phase'] = 'meeting'
        v.update(tick=29000, revision=10, meeting=previous)
        assert not player.step(frame)
        v['activity']['details']['codes'] = ['case-empty' if budget else 'case-full']
        v.update(tick=29500, revision=11)
        assert not player.step(frame)
        v.update(tick=43000, revision=12)
        d = player.step(frame)
        assert d and d.kind == 'vote' and d.target == (other if budget else own), d
        player.retire()
    print('PASS Mind Game bid budget, no double-press, shop, private case and repeat elections')
    player = Player('b', desk)
    frame = view('Deathrace', 5, 'Stock')
    v = frame['view']
    v['field']['cue'].update(goals=[])
    player.step(frame)
    v.update(tick=10500, revision=2)
    assert player.step(frame) is None
    v['activity'].update(moving=True, current=dict(kind='roam', target=65, number=0, state='moving'))
    v.update(tick=12000, revision=3)
    assert player.step(frame).kind == 'cancel'
    player.retire()
    for item in (0, 2, 4):
        player = Player('b', desk)
        frame = view('Deathrace', 5, 'Stock')
        v = frame['view']
        v['powers'].update(kill=True, ability_ready=True)
        v['field']['cue'].update(selection=item)
        player.step(frame)
        v.update(tick=10500, revision=2)
        d = player.step(frame)
        assert d and d.kind == {0: 'roam', 2: 'kill', 4: 'vanish'}[item], d
        player.retire()
    for outcome in ('blocked', 'unknown'):
        player = Player('b', desk)
        frame = view('Deathrace', 6, 'Submerged')
        v = frame['view']
        v['nearby'] = []
        player.step(frame)
        v.update(tick=10500, revision=2)
        d = player.step(frame)
        assert d and d.kind == 'roam' and d.target == 64
        player.queued(d, 1)
        frame['events'] = [dict(action=1, id=1, kind=d.kind, tick=10600, outcome=outcome, detail='no-deck-route')]
        v.update(tick=10700, revision=3)
        player.step(frame)
        assert not player.allowed(d)
        frame['events'] = []
        v.update(tick=12200, revision=4)
        again = player.step(frame)
        if outcome == 'blocked':
            assert player.retry[d] == 12100 and again == d
        else:
            assert not player.allowed(d) and again != d
        player.retire()
    print('PASS temporary lift outages release a visible checkpoint, uncertain moves stay fenced')
    for shortcut in (True, False):
        player = Player('b', desk)
        frame = view('Deathrace', 1, 'Stock')
        v = frame['view']
        v['nearby'] = []
        v['powers'].update(vent=True, ability_ready=True)
        v['vents'] = [dict(id=1, x=19., y=12., range=1., links=[8], reachable=True, allowed=True),
                      dict(id=8, x=28., y=12., range=1., links=[1], reachable=False, allowed=True)]
        cue = v['field']['cue']
        cue.update(selection=0, shortcut=[1, 8])
        assert validate(v) == v['field']
        player.step(frame)
        v.update(tick=4000, revision=2)
        d = player.step(frame)
        assert d and d.kind == 'vent' and d.target == 1, d
        v.update(tick=4200, revision=3, in_vent=True, inside=1)
        assert not player.step(frame)
        if not shortcut:
            cue.pop('shortcut')
        v.update(tick=5600, revision=4)
        d = player.step(frame)
        assert d and (d.kind, d.target) == (('vent_move', 8) if shortcut else ('exit_vent', 1)), d
        if shortcut:
            v.update(tick=6200, revision=5, inside=8)
            assert not player.step(frame)
            v.update(tick=6920, revision=6)
            d = player.step(frame)
            assert d and d.kind == 'exit_vent' and d.target == 8, d
        v.update(tick=9000, revision=7, in_vent=False, inside=-1)
        cue.update(selection=3)
        d = player.step(frame)
        assert d and d.kind == 'vanish', d
        cue.update(shortcut=[1, 4])
        try:
            validate(v)
        except IndependentRuntimeError:
            pass
        else:
            raise AssertionError('bad duct pair')
        player.retire()
    print('PASS race shortcut, route withdrawal, exit and energy drink away from opponents')
    for sector in (0, 4):
        player = Player('b', desk)
        frame = view('NaturalDisasters', 2, 'Stock')
        v = frame['view']
        v.update(x=31., nearby=[])
        v['field']['cue'].update(escape=sector)
        assert validate(v) == v['field']
        player.step(frame)
        v.update(tick=4000, revision=2)
        action = player.step(frame)
        assert action and action.kind == 'roam' and action.target == (65 if sector == 0 else 64), action
        v['field']['cue']['escape'] = 9
        try:
            validate(v)
        except IndependentRuntimeError:
            pass
        else:
            raise AssertionError('invalid warning bearing')
        player.retire()
    print('PASS visible disaster warning steers away and rejects invalid bearings')
    for compass in (0, 4):
        player = Player('b', desk)
        frame = view('DoomTag', 3, 'Stock')
        v = frame['view']
        v.update(x=31., nearby=[])
        v['field']['cue'].update(selection=compass, target=-1)
        assert validate(v) == v['field']
        player.step(frame)
        v.update(tick=4000, revision=2)
        action = player.step(frame)
        assert action and action.kind == 'roam' and action.target == (65 if compass == 0 else 64), action
        player.retire()
    print('PASS Doom Tag uses a displayed compass for travel without disclosing a hidden player')
    for partner in (True, False):
        player = Player('b', desk)
        frame = view('HotPotato', 2, 'Stock')
        v = frame['view']
        v['field']['cue']['target'] = 2
        if partner:
            v['nearby'].append(dict(v['nearby'][0], id=6, color=4, distance=1.1, x=20.1))
        assert validate(v) == v['field']
        player.step(frame)
        v.update(tick=4000, revision=2)
        action = player.step(frame)
        if partner:
            assert action and action.kind == 'kill' and action.target == 6, action
        else:
            assert not action or action.kind == 'roam', action
            v.update(tick=6800, revision=3)
            action = player.step(frame)
            assert action and action.kind == 'kill' and action.target == 2, action
        v['field']['cue']['carrier'] = False
        try:
            validate(v)
        except IndependentRuntimeError:
            pass
        else:
            raise AssertionError('cyan marker without a potato')
        player.retire()
    print('PASS Hot Potato favors a new runner but preserves a two-player return')
    for mode in ('DoomTag', 'FFA', 'SoloPVP', 'HideAndSeek', 'Speedrun', 'BedWars'):
        player = Player('b', desk)
        frame = view(mode, 6, 'Submerged')
        v = frame['view']
        v['field']['places'][1].update(x=36., y=-36.)
        v['field']['cue'].update(target=-1, goals=[])
        v.update(nearby=[])
        v['powers'].update(kill=True)
        assert validate(v) == v['field']
        player.step(frame)
        v.update(tick=4000, revision=2)
        player.pilot.searched[64] = 3400
        action = player.step(frame)
        assert action and action.kind == 'roam' and action.target == 65, (mode, action)
        player.retire()
    print('PASS searches without bearings prioritize unexplored rooms across decks')
    for fighting in (False, True):
        player = Player('b', desk)
        frame = view('Quiz', 2, 'Stock')
        v = frame['view']
        v['powers'].update(kill=True, range=2., cooldown=0.)
        v['field']['cue'].update(selection=1 if fighting else -1, goals=[], question='')
        v['nearby'][0].update(distance=1., targetable=True, ally=False)
        assert validate(v) == v['field']
        player.step(frame)
        v.update(tick=4200, revision=2)
        action = player.step(frame)
        if fighting:
            assert action and action.kind == 'kill' and action.target == v['nearby'][0]['id'], action
        else:
            assert not action, action
        player.retire()
    print('PASS Quiz duel requires a personal arena prompt and a targetable encounter')
    player = Player('b', desk)
    frame = view('Quiz', 2, 'Stock')
    v = frame['view']
    marker = dict(v['field']['places'][0], id=109, name='Outside', x=8.5, y=-12.75, radius=.42)
    v['field']['places'].append(marker)
    v['field']['cue'].update(selection=1, goals=[dict(place=109, need=0, count=1, answer='4')])
    v['area'] = 'Hallway'
    assert validate(v) == v['field']
    player.step(frame)
    v.update(tick=4000, revision=2)
    assert not player.step(frame)
    v['field']['cue']['goals'][0]['count'] = 0
    v.update(tick=4100, revision=3, area='Office')
    action = player.step(frame)
    assert action and action.kind == 'roam' and action.target == 109, action
    player.retire()
    print('PASS a highlighted Quiz answer counts in any corridor until the marker disappears')
    for balanced, rush in ((True, False), (False, False), (True, True), (False, True)):
        player = Player('b', desk)
        frame = view('Mingle', 2, 'Stock')
        v = frame['view']
        v.update(area='Laboratory', x=28., nearby=[])
        board = [dict(place=64, count=6, need=5, answer=''), dict(place=65, count=0, need=1, answer='')]
        v['field']['cue']['goals'] = board
        v['field']['cue']['selection'] = 2 if rush else -1
        assert validate(v) == v['field']
        player.step(frame)
        v.update(tick=4000, revision=2)
        assert not player.step(frame)
        if balanced:
            board[0]['count'], board[1]['count'] = 5, 1
        v.update(tick=4500 if rush else 11300, revision=3)
        action = player.step(frame)
        if balanced:
            assert not action, action
        else:
            assert action and action.kind == 'roam' and action.target == 65, action
        player.retire()
    print('PASS Mingle rechecks the displayed count before volunteering to move')
    # The board shows a single opening. With multiple runners, both early
    # volunteers and runners waiting for the room count must be possible.
    waits = []
    for seed in range(36):
        player = Player('b', desk)
        frame = view('Mingle', 2, 'Stock')
        v = frame['view']
        v.update(area='Laboratory', x=28., nearby=[])
        cue = v['field']['cue']
        cue.update(selection=22, goals=[dict(place=64, count=4, need=2, answer=''),
                                       dict(place=65, count=1, need=2, answer='')])
        player.step(frame)
        player.rng.seed(seed)
        v.update(tick=4000, revision=2)
        assert not player.step(frame)
        waits.append(player.pilot.depart_at - player.now)
        # The opening disappeared, even though this room is still crowded.
        cue['goals'][1]['count'] = 2
        v.update(tick=9400, revision=3)
        assert not player.step(frame)
        player.retire()
    assert min(waits) > 0 and min(waits) < 1100 and max(waits) > 2000, waits
    print('PASS Mingle staggers a crowd heading for one opening and stops when it fills')
    for closer in (True, False):
        player = Player('b', desk)
        frame = view('Mingle', 2, 'Stock')
        v = frame['view']
        v.update(area='Laboratory', x=29. if closer else 28.)
        v['nearby'][0].update(x=28. if closer else 29., distance=1.)
        v['field']['cue'].update(selection=4, goals=[
            dict(place=64, count=2, need=1, answer=''), dict(place=65, count=0, need=1, answer='')])
        player.step(frame)
        v.update(tick=4000, revision=2)
        assert not player.step(frame)
        v.update(tick=4880, revision=3)
        action = player.step(frame)
        assert (action is not None) == closer, action
        if closer:
            assert action.kind == 'roam' and action.target == 65
        else:
            v.update(tick=8900, revision=4)
            assert player.step(frame).target == 65
        player.retire()
    print('PASS Mingle leaves time for a closer visible neighbour, then retries if needed')
    # One more occupant on the board than the suits a guest can see.
    # The nearest guest gets the early opportunity. The others remain
    # independent even though the board takes several ticks to refresh.
    waits = []
    for i in range(5):
        player = Player('b', desk)
        frame = view('Mingle', 7, 'LevelImposter')
        v = frame['view']
        mate = v['nearby'][0]
        v.update(area=v['field']['places'][0]['name'], x=28.+i*.2, color=i,
                 nearby=[dict(mate, id=j+1, color=j, x=28.+j*.2, distance=abs(i-j)*.2)
                         for j in range(5) if j != i])
        board = [dict(place=64, count=6, need=5, answer=''), dict(place=65, count=0, need=1, answer='')]
        v['field']['cue'].update(selection=24, goals=board)
        player.step(frame)
        player.rng.seed(0)
        v.update(tick=4000, revision=2)
        assert not player.step(frame)
        waits.append(player.pilot.depart_at - player.now)
        v.update(tick=4870, revision=3)
        action = player.step(frame)
        assert (action is not None) == (i == 4), action
        if i != 4:
            board[0]['count'], board[1]['count'] = 5, 1
            v.update(tick=12500, revision=4)
            assert not player.step(frame)
        player.retire()
    assert waits[-1] < 800 and waits[0] > waits[1] > waits[2] > waits[3] > 2000, waits
    print('PASS partial visibility and delayed room counts allow a single Mingle volunteer')
    for storm in (0, 1):
        survivor = Player('b', desk)
        frame = view('NaturalDisasters', 2, 'Stock')
        v = frame['view']
        v['nearby'] = []
        v['field']['cue'].update(selection=storm, goals=[dict(place=65, need=0, count=-1, answer='')])
        assert validate(v) == v['field']
        survivor.step(frame)
        v.update(tick=4000, revision=2)
        action = survivor.step(frame)
        assert action and action.kind == 'roam' and action.target == 65, (storm, action)
        survivor.retire()
    print('PASS shelter and travel limited to the surviving building in the public bulletin')
    player = Player('b', desk)
    frame = view('SoloPVP', 1, 'Stock')
    v = frame['view']
    player.step(frame)
    v.update(tick=4000, revision=2)
    v['activity']['details']['uncertain'] = [dict(kind='kill',target=v['nearby'][0]['id'])]
    action = player.step(frame)
    assert action and action.kind == 'roam', action
    player.retire()
    player = Player('b', desk)
    frame = view('CaptureTheFlag', 1, 'Stock')
    v = frame['view']
    v['powers']['basis'] = 'Phantom'
    v.update(x=28., nearby=[])
    player.step(frame)
    v.update(tick=4500, revision=2)
    action = player.step(frame)
    assert action and action.kind == 'vanish', action
    v['field']['cue']['goals'][0]['place'] = 65
    v['field']['cue']['carrier'] = True
    v.update(tick=6000, revision=3)
    action = player.step(frame)
    assert action and action.kind == 'roam' and action.target == 65, action
    player.retire()
    print('PASS no pursuit of a fenced target and Pick Up then return to home base')
    for kind in ('StopAndGo', 'DoomTag'):
        player = Player('b', desk)
        frame = view(kind, 1, 'Stock', tasks=True)
        v = frame['view']
        v['field']['cue'].update(stop_axes=15, target=-1)
        player.step(frame)
        v.update(tick=4000, revision=2)
        d = player.step(frame)
        assert d is None if kind == 'StopAndGo' else d is None or d.kind != 'kill'
        player.retire()
    for key in ('other_roles', 'target', 'question'):
        v = view('DoomTag', 2, 'Stock')['view']
        v['field']['cue'][key] = 3 if key == 'target' else 'no'
        try:
            validate(v)
        except IndependentRuntimeError:
            pass
        else:
            raise AssertionError(key)
    opts = [Option('roam', k, 0, 0, k, 1., 2., site='Lab') for k in (64,65)]
    assert not resolve(Proposal('Go to Lab','Lab'), opts)
    print('PASS red-light stop, no unmarked attack, offscreen target and injected fact rejected, duplicate names')
    from copy import deepcopy
    from private_destinations import Context, Trip, DestinationDesk
    from dataclasses import replace
    from unittest.mock import Mock
    chart = ((64,8,'Upper Lobby'), (65,9,'Ballast'), (66,10,'Reactor'))
    spaces = tuple(Option('roam', k, 0, 0, k, float(k), 2., site=name) for k, _, name in chart[1:])
    wires = Option('to_task', 7, 0, 0, 65, 65., 1., console=1, label='wires', site='Ballast')
    start = replace(wires, target=8, label='start reactor', console=2)
    duties = spaces + (wires, start)
    for goal, chosen in [('start reactor',start),('repair wires',wires),('wiring',wires),
                         ('wire repair',wires),('clear wires',wires),('wire repair at Reactor',None),
                         ('fix wires in Reactor',None),('finish wires at Ballast',wires),
                         ('Reactor',spaces[1]),('avoid Ballast',None),('Ballast task',None)]:
        assert resolve(Proposal(goal,goal), duties) == chosen, goal
    assert not resolve(Proposal('wires','wires'), duties + (replace(wires, target=9),))
    c = Context('test','b','local',1,1,1,1,(),0,ship='Submerged',chart=chart)
    old = Option('roam', 64, 0, 0, 64, 64., 2., site='Upper Lobby')
    for case in ('ok', 'early', 'wrong', 'closed', 'same-name', 'withdrawn'):
        routes = DestinationDesk(Mock(), lambda:4., embedded=True)
        state = replace(c, chart=chart + ((67,11,'Upper Lobby'),)) if case=='same-name' else c
        job = Trip(state, spaces, (old.x,old.y), (), 4., 1, sent=2., ready=4., inbound=17,
                   underway=old.site)
        job.receive({'goal':'Upper Lobby then Ballast'},True)
        routes.jobs['b'] = job
        if case != 'early':
            routes.finish_stop('b',18 if case=='wrong' else 17,'roam',
                               'blocked' if case=='closed' else 'confirmed','arrival')
        live = spaces[1:] if case=='withdrawn' else spaces
        chosen, receipt = routes.consider(state,live,(old.x,old.y),(),choose=True,default=spaces[1])
        assert chosen == (spaces[0] if case=='ok' else None), (chosen,case)
        assert (receipt['source']=='model') == (case=='ok'), case
        assert routes.joined_trips == int(case=='ok'), case
    player = Player('b', desk)
    player.v = dict(field=dict(provider='Submerged',map=6))
    example = dict(type=148,submerged=True,map=6)
    assert player._assignment_name(example)=='sort scuba gear'
    assert player._assignment_name(dict(example,map=3))==''
    assert player._assignment_name(dict(type=24))=='measure weather'
    player.v['field']['provider'] = 'LevelImposter'
    assert not player._assignment_name(example)
    player.retire()
    print('PASS chart-specific travel receipts, exact duty names, ambiguous tasks and stale map rejection')
    from private_engine import value_grammar, values, public_quiz
    import json
    from private_modes import quiz_wait
    origin = dict(x=0., y=0., walk={'speed':3.5})
    rooms = [dict(x=2.,y=2.), dict(x=11.,y=5.)]
    assert 7000 < quiz_wait(origin, 17, rooms) < 11000
    assert quiz_wait(origin, -1, rooms) == 5350
    assert quiz_wait(origin, 2, rooms) == 0
    assert quiz_wait(origin, 60, rooms) == 11500
    assert quiz_wait(dict(origin, walk=None), 17, rooms) < quiz_wait(origin, 17, rooms)
    assert quiz_wait(origin, 17, rooms[:1]) > quiz_wait(origin, 17, rooms)
    ctx = Context('test','b','local',1,1,1,1,(),0,quiz=('Which is greater?',(('Office','21'),('Admin','12'))))
    trip = Trip(ctx, (), (0.,0.), (), 0., 1)
    quiz = json.loads(trip.prompt(embedded=True))
    assert value_grammar(quiz['schema']) == ('quiz', 'root ::= [AB]')
    assert 'Office' not in str(quiz['messages'])
    messages, schema = quiz['messages'], quiz['schema']
    assert public_quiz(messages, schema)
    assert not public_quiz(messages + [messages[0]], schema)
    assert not public_quiz(json.loads(trip.prompt())['messages'], schema)
    assert not public_quiz(messages, {'properties':{}})
    for patch in ({'plan':'Admin'}, {'answers':{'A':'21'}}, {'answers':{'A':'21','B':'2'*81}},
                  {'question':'<private>'}, {'question':'?'*185}, {'question':None}):
        more = deepcopy(messages)
        more[1]['content'] = json.dumps(dict(json.loads(more[1]['content']), **patch), separators=(',',':'))
        assert not public_quiz(more, schema)
    assert not public_quiz([dict(messages[0], name='A'), messages[1]], schema)
    assert quiz['output_tokens'] == 1
    trip.receive(values({'finish_reason':'length','message':{'content':'B'}}, 'quiz'), True)
    for kind, short in [('quiz','C'), ('quiz','AA'), ('quiz','A '), ('quiz',''), ('goal','A'), ('ballot','A')]:
        try:
            trip.receive(values({'finish_reason':'length','message':{'content':short}}, kind), True)
        except ValueError:
            continue
        raise AssertionError((kind, short))
    trip.receive(values({'finish_reason':'stop','message':{'content':'A'}}, 'quiz'), True)
    assert trip.proposal.destination == 'Office'
    trip.receive({'quiz_letter':'B'}, False)
    assert trip.proposal.destination == 'Admin'
    for bad in ('C', 'a', 'A ', '', 'AB', None, 0):
        try:
            trip.receive({'quiz_letter':bad}, True)
        except ValueError:
            continue
        raise AssertionError('invalid answer admitted')
    player = Player('b', desk)
    frame = view('Speedrun', 1, 'Stock', tasks=True)
    v = frame['view']
    other = deepcopy(v['tasks'][0])
    other['id'] = 4
    other['stops'][0].update(x=29.,room=23)
    v['tasks'].append(other)
    v['activity']['details']['tasks'][0]['count'] = 3
    v['activity']['details']['tasks'].append(dict(id=4,stage=0,count=1,ready_at=0,submitted=False,stop=0))
    player.step(frame)
    v.update(tick=4000,revision=2)
    d = player.step(frame)
    assert d.kind == 'to_task' and d.target == 4
    player.retire()
    print('PASS Quiz letters bound to current rooms and Speedrun prioritizes a clock renewal')
    frame = view('Speedrun', 6, 'Submerged', tasks=True)
    v = frame['view']
    across = dict(x=19., y=12. - 48.119)
    assert 17.99 < maps.travel_distance(v, across) < 18.01
    assert 1.99 < maps.travel_distance(dict(v, dead=True), across) < 2.01
    assert maps.travel_distance(dict(v, field={'provider':'Custom','map':6}), across) > 48
    v['tasks'][0].update(type=130)
    v['activity']['details']['tasks'][0]['count'] = 2
    other = deepcopy(v['tasks'][0])
    other.update(id=4, type=145)
    other['stops'][0].update(**across,room=23)
    v['tasks'].append(other)
    v['activity']['details']['tasks'].append(dict(id=4,stage=0,count=1,ready_at=0,submitted=False,stop=0))
    player = Player('b', desk)
    player.step(frame)
    v.update(tick=4000,revision=2)
    d = player.step(frame)
    assert d.kind == 'to_task' and d.target == 4
    player.retire()
    print('PASS Submerged deck travel and clock renewal stay separate from interaction range')
    from private_social import Notebook, sighting_room
    doorway = view('Standard', 6, 'Submerged')['view']
    doorway['field']['places'][0].update(name='UpperCentral',room=130)
    doorway['nearby'][0].update(place=64, color=4)
    doorway['nearby'].append(dict(doorway['nearby'][0], id=3, color=3, place=0))
    visible = dict(index=0, color=0, x=19.75, y=12., reachable=True, place=64)
    doorway['bodies'] = [visible]
    witness = Notebook(('VM',1,1,1,1))
    witness.observe(doorway)
    assert witness.room == 'Upper Hallway'
    assert witness.report == (doorway['tick'], 'Upper Central', 'Red'), witness.report
    assert witness.seen[2].room == witness.memory.visible[2].room == 'Upper Central'
    assert witness.seen[3].room == 'Upper Hallway' and not witness.memory.groups
    assert sighting_room(doorway, dict(visible, place=0, y=-36.), 'room') == 'Lower Hallway'
    assert sighting_room(doorway, dict(visible, place=120), 'room') == 'room'
    assert sighting_room(doorway, dict(visible, place='Secret'), 'room') == 'room'
    assert sighting_room(doorway, {}, 'legacy') == 'legacy'
    print('PASS a doorway separates visible bodies and people from the observer room')

    from private_voice import original, voice_prompt
    from private_social import location
    doorway['meeting'] = dict(players=[dict(id=2, color=4, dead=False, disconnected=False)])
    def heard(sequence, text):
        return witness.hear(dict(player=2, sequence=sequence, text=text), doorway)
    old = dict(witness.seen)
    assert heard(1, 'I was in Upper Central.').room == 'Upper Central'
    assert not heard(2, 'I was in Admin.').account
    assert not heard(3, 'I was in upper.').account
    assert not heard(4, 'I was in Upper Central?').account
    assert heard(5, 'Meet me in Filtration').room == 'Filtration'
    assert 'Filtration' in witness.meetup_note() and witness.seen == old
    assert location('I was at upper.') == ('Upper Engine', True)
    facts = {'you':'Brown', 'ship':'Submerged', 'you reported':'Lime down near Lower Hallway',
             'you said':["Lime's body was found in the lower hallway."]}
    assert not original('Lime was in the lower hallway.', facts)
    assert original('Lime was in the upper hallway.', facts)
    assert original('Lime was in the lower hallway earlier.', facts)
    assert original('Lime was in the lower hallway?', facts)
    assert original('Lime was in the lower hallway.', dict(facts, question='Where was Lime?'))
    query = 'Blue: Brown where do you fix oxygen?'
    ask = {'you': 'Brown', 'public chat':[query], 'question mentioning me':query,
           'living colors':['Brown','Blue'], 'meeting':'button by Blue'}
    for ship in (*maps.MAPS, 'Submerged','LevelImposter','custom ship'):
        prompt = voice_prompt(dict(ask, ship=ship), embedded=True)
        assert ('two oxygen keypads' in str(prompt)) == (ship == 'The Skeld'), ship
    print('PASS room claims, invitations and direct repair questions follow this ship only')
    for hostile in (False, True):
        mask = view('Standard', 6, 'Submerged', tasks=True)
        suit = mask['view']
        if hostile:
            suit['powers'].update(role='Impostor', faction='Impostor', basis='Impostor', tasks=False)
        suit['alarms'] = [dict(system=130, remaining=19., state=0, stops=[
            dict(id=0, room=130, x=19., y=-36., reachable=False),
            dict(id=0, room=130, x=27., y=13., reachable=False)])]
        actor = Player('b', desk)
        actor.step(mask)
        suit.update(tick=4000, revision=2)
        decision = actor.step(mask)
        assert decision and (decision.kind, decision.target, decision.number) == ('to_alarm',130,1), decision
        actor.queued(decision, 1)
        mask['events'] = [dict(action=1, id=1, kind='to_alarm', tick=4050, outcome='blocked', detail='footprint-7-grid')]
        suit.update(tick=4110, revision=3)
        assert actor.step(mask) is None
        assert actor.personal_mask() is None and actor.retry[decision] == 5550
        mask['events'] = []
        suit.update(tick=5120, revision=4)
        assert actor.step(mask) is None  # No unrelated work during the short retry pause.
        suit.update(tick=5700, revision=5)
        assert actor.step(mask) == decision
        assert actor.personal_mask() == decision
        stops = suit['alarms'][0]['stops']
        suit['alarms'][0]['stops'] = []
        suit.update(tick=6100, revision=6)
        assert actor.step(mask) is None
        suit['alarms'][0]['stops'] = stops
        suit.update(tick=6420, revision=7)
        assert actor.step(mask) == decision
        suit['alarms'][0].update(state=1,stops=[])
        assert actor.personal_mask() is None
        actor.retire()
    print('PASS a personal mask on this deck matters to crew and impostors')
    desk.close()


if __name__ == '__main__':
    check()
