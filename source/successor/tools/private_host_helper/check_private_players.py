"""One offline pass over all policies, plus stale authority and allegiance smoke checks.
Synthetic views exercise the dispatcher only. This is not evidence of any live role effect.
"""
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / 'bot'))
sys.path.insert(0, str(Path(__file__).resolve().parent))
from private_classic import GHOSTS, ROLES, MODIFIERS, CONDITIONS
from private_player import Player
from private_language import LanguageDesk
from check_private_language import frame


def sample(role, modifier=None):
    item = frame()
    item.update(permission='sample', events=[], phase='playing', closed=False)
    v = item['view']
    ghost = role in GHOSTS
    p = dict(role='Crewmate' if ghost else role, faction='Crewmate', ghost=role if ghost else '',
             basis='GuardianAngel' if ghost else 'Impostor', modifiers=[modifier] if modifier else [],
             pet=True, report=True, ability_ready=True, tasks=True, kill=not ghost, vent=True,
             range=1.5, shifted=False, invisible=False, immobile=False, charges=3,
             cooldown=0, sabotage=True, allies=[], options=dict(vital_battery=5))
    s = dict(signs=[], cues=[], region=0, restricted=0, blocked=False, hooks=65535, necronomicon=False,
             done=1, total=3, timer=30, vote_select=True, pet_attack=False, pet_skill=True, hold=False,
             direction=-1, overrule=False, images=[2], instrument=None)
    v.update(powers=p, revision=1, x=0., y=0., area='Cafeteria', color=1, in_vent=False, dead=ghost,
             can_sabotage=False, walk=dict(stable=13, duration_ms=320, queue=0), inside=-1,
             meeting=None, alarms=[], tasks=[], bodies=[], vents=[], button=None,
             nearby=[dict(id=2, color=2, distance=.8, targetable=True, x=.8, y=.0, ally=False)])
    v['activity'].update(moving=False, pending=False, current=None)
    v['activity']['details'].update(signals=s, attack_at=0, ability_at=0, pet=True,
        judge=False, select_meeting=False, tasks=[], vent_at=0, sabotages=0, uncertain=[])
    return item


def current_host_roles(desk):
    from private_voice import mission
    assert len(ROLES)==443 and len(GHOSTS)==11 and len(MODIFIERS)==112
    for book, crowd, cooldown, expected in (
            (False,'alone',0,True), (False,'other',0,False),
            (True,'other',0,True), (True,'ally',0,False), (True,'self',0,False),
            (True,'alone',2,False), (False,'hidden',0,False)):
        f = sample('Tundra')
        v = f['view']
        v['powers'].update(faction='Coven', cooldown=cooldown)
        v['activity']['details']['signals']['necronomicon'] = book
        other = v['nearby'][0]
        if crowd in ('other','ally'):
            v['nearby'].append(dict(other,id=6,color=4,ally=crowd=='ally',distance=1.1,x=1.1))
        elif crowd=='self':
            other['ally'] = True
        elif crowd=='hidden':
            other['visible'] = False
        a = Player('b',desk)
        a.step(f)
        assert a.role=='Tundra' and a.objective.allegiance=='coven' and not a.warning
        assert 'Necronomicon' in mission(a.p)
        attack = a.power()
        assert bool(attack and attack.kind=='kill') == expected, (book,crowd,attack)
        if expected:
            assert attack.target in (2,6)
        a.retire()
    for basis, pictures, jam, expected in (('SpiritGuide',[2],False,True),
            ('SpiritGuide',[],False,False), ('SpiritGuide',[4],True,False),
            ('GuardianAngel',[2],False,False)):
        f = sample('Influencer')
        v = f['view']
        v['powers'].update(basis=basis,charges=0)
        v['activity']['details']['signals']['images'] = pictures
        if jam:
            v['alarms'] = [dict(system=14,state=1,stops=[])]
        a = Player('b',desk)
        a.step(f)
        assert a.role=='Influencer' and a.objective.allegiance=='crew' and not a.warning
        assert 'Spirit Guide' in mission(a.p,dead=True)
        cue = a.power()
        assert bool(cue and cue.kind=='guide') == expected, (basis,pictures,jam,cue)
        if expected:
            assert cue.target==2 and cue.number in pictures
        a.retire()
    print('PASS 8.1.2 Tundra freeze, ally avoidance and Influencer picture permissions')


def completed_stride(desk):
    from private_player import Decision
    f, p = sample('Crewmate'), Player('b', desk)
    v = f['view']
    v.update(nearby=[], tick=5000)
    p.step(f)
    action = Decision('roam', 7)
    p.queued(action, 1)
    p.current = dict(kind='roam', target=7, number=0, until=18000, state='moving')
    for tick, x in ((5200, 0.), (5310, .23)):
        p.now = tick
        v.update(x=x)
        p._measure_walk()
    p._remember_arrival(Decision('roam', 9), 5340)
    assert p.arrival_heading is None
    p._remember_arrival(action, 6000)
    assert p.arrival_heading is None
    p._consume([dict(id=1, action=1, outcome='confirmed', kind='roam', detail='arrival', tick=5340)])
    assert p._carry_heading() is None
    p.current, p.now = None, 5910
    assert p._carry_heading() == (1., 0.)
    def options(**kw):
        choices = []
        p.rng.seed(7)
        result = p.roam(destinations=choices, **kw)
        return result, {o.target: score for score, o in choices}
    after = options()
    direct = options(direction=4)
    preview = options(preview_from=(v['x'], v['y']))
    escape = options(flee=True)
    p.alarm.add(3)
    assert p._carry_heading() is None
    p.alarm.clear()
    v.update(x=3.)
    assert p._carry_heading() is None
    v.update(x=.23)
    p.now = 6641
    assert p._carry_heading() is None
    neutral = options()
    assert neutral[1].keys() == after[1].keys() and neutral[1] != after[1]
    assert direct == options(direction=4) and preview == options(preview_from=(v['x'], v['y']))
    assert escape == options(flee=True)
    p.queued(after[0], 2)
    assert p.arrival_heading is None
    assert all(180 <= p._room_pause(7) <= 720 for _ in range(8))
    p.finished = True
    assert p.policy.approach == 'work' and p.objective.friendly
    from unittest.mock import patch
    with patch.object(p.rng, 'random', return_value=.68):
        v['nearby'] = [{'visible':False}]
        assert 180 <= p._room_pause(7) <= 720
        v['nearby'] = [{'visible':True}]
        assert 1150 <= p._room_pause(7) <= 2450
        assert 180 <= p._room_pause(16) <= 720
        p.urgent = True
        assert 180 <= p._room_pause(7) <= 720
        p.urgent = False
        p.alarm = {7}
        assert 180 <= p._room_pause(7) <= 720
    p.retire()
    print('PASS recent stride and room pauses respond to visible company after tasks, with all goals preserved')


def smoke():
    desk = LanguageDesk()
    conditions = set()
    try:
        current_host_roles(desk)
        completed_stride(desk)
        field_decisions(desk)
        busy_station(desk)
        panel_window(desk)
        vent_transitions(desk)
        pack_ballots(desk)
        meeting_highlights(desk)
        for name in list(ROLES) + list(MODIFIERS):
            current = name if name in ROLES else 'Crewmate'
            f = sample(current, name if name in MODIFIERS else None)
            a = Player('b', desk)
            v = f['view']
            a.step(f)
            assert a.policy.name == current, name
            v.update(tick=22000, revision=2)
            action = a.step(f)
            if action:
                a.queued(action, 1)
            for rule in a.policy.rules:
                conditions.add(rule.trigger)
                a.trigger(rule, v['nearby'][0] if rule.subject else None)
            f.update(phase='meeting')
            v.update(tick=24100, life=2, revision=3, meeting=frame()['view']['meeting'], nearby=[])
            a.step(f)
            v['meeting']['seconds_left'] = 2.
            v.update(tick=51000, revision=4)
            vote = a.step(f)
            if not v['dead']:
                assert vote and vote.kind == 'vote', name
            a.retire()
        assert conditions == CONDITIONS
        # A send alone does not advance the sabotage policy. A fresh
        # observation must support the transition and the next action.
        room, actor = sample('Impostor'), Player('b', desk)
        v = room['view']
        v['powers'].update(faction='Impostor')
        v.update(can_sabotage=True, nearby=[])
        v['activity']['details']['sabotages'] = sum(1 << i for i in (3, 7, 8, 14))
        actor.step(room)
        v.update(tick=31000, revision=2)
        actor.step(room)
        comms = actor.divert()
        assert comms.target == 14
        actor.queued(comms, 31)
        event = dict(id=1, action=31, kind='sabotage', outcome='sent', detail='', tick=31010)
        actor._consume([event])
        assert actor.sabotaged == 0 and actor.divert() is None
        actor._consume([dict(event, id=2, outcome='confirmed', detail='alarm-active')])
        assert actor.sabotaged == 1
        actor.now = 72000
        assert actor.divert().target == 7
        original = v.get('field')
        v['field'] = dict(map=6, provider='Submerged')
        assert actor.divert().target == 8
        actor.details['sabotages'] &= ~(1 << 8)
        assert actor.divert().target == 7
        actor.details['sabotages'] |= 1 << 8
        v['field'] = original
        actor.sabotaged, actor.last_disruption = 2, 7
        assert actor.divert().target == 8
        v['x'] = 4.
        assert actor.divert().target == 3
        actor.last_disruption = 3
        assert actor.divert().target == 8
        for critical in (3, 21, 58):
            actor.previous_disruption, actor.last_disruption = 14, critical
            alternate = 57 if critical == 3 else 7
            actor.details['sabotages'] = sum(1 << i for i in (critical, alternate, 14))
            assert actor.divert().target == alternate
            actor.details['sabotages'] = 1 << critical
            assert actor.divert().target == critical
        actor.details['sabotages'] = 0
        assert actor.divert() is None
        room, crew = sample('Crewmate'), Player('b', desk)
        v = room['view']
        crew.step(room)
        one = dict(room=3, x=0., y=0., reachable=True)
        two = dict(room=3, x=0., y=2.4, reachable=False)
        v.update(tick=9000, revision=2, player=1, alarms=[dict(system=3, stops=[one, two], remaining=4)])
        crew.step(room)
        assert crew.repair().kind == 'repair' and crew.repair().number == 0
        v['alarms'][0]['remaining'] = 29
        assert crew.repair().kind == 'to_alarm' and crew.repair().number == 1
        two['y'] = 6.6
        assert crew.repair().number == 1
        v['player'] = 2
        assert crew.repair().number == 0
        v['player'] = 1
        two['y'] = 2.4
        # Two players with the same default preference can arrive from
        # different ends of the map. Never consult the other player's plan.
        one['reachable'] = False
        v.update(x=12., y=6.)
        assert crew.repair().number == 1
        v.update(y=-6.)
        assert crew.repair().number == 0
        v.update(x=0., y=0.)
        one['reachable'] = True
        # The UI list order need not match console IDs. Even near the
        # deadline there is no benefit to doubling up on the same hand.
        one['id'], two['id'] = 1, 0
        crew.details['busy_scanner'] = 1
        v['alarms'][0]['remaining'] = 6
        assert crew.repair().kind == 'to_alarm' and crew.repair().number == 1
        crew.details['busy_scanner'] = -1
        assert crew.repair().kind == 'repair' and crew.repair().number == 0
        crew.s['restricted'] = 3
        assert crew.repair() is None
        crew.s['restricted'] = 0
        # Local keypad completion applies to that console id, not to
        # its position in the fixture array or a hidden teammate.
        for system in (14, 58):
            v.update(alarms=[dict(system=system, stops=[one, two], remaining=44,
                                  keypad=True, solved_here=-1)])
            v.update(tick=v['tick'] + 200, revision=v['revision'] + 1)
            crew.step(room)
            assert crew.repair().kind == 'repair' and crew.repair().number == 0
            v['alarms'][0]['solved_here'] = 1
            assert crew.repair().kind == 'to_alarm' and crew.repair().number == 1
            assert not crew._watching_keypad()  # bystander
            crew._keypad_watch = system, 0, crew.now + 12000
            assert crew._watching_keypad()
            v['alarms'][0]['solved_here'] = -1
            assert not crew._watching_keypad() and crew.repair().kind == 'repair'
            v['alarms'][0]['solved_here'] = 1
            crew._keypad_watch = system, 0, crew.now
            assert not crew._watching_keypad()
            crew._keypad_watch = system, 0, crew.now + 12000
            one['reachable'] = False
            assert not crew._watching_keypad()
            one['reachable'] = True
        v.update(alarms=[dict(system=57, stops=[], remaining=0)])
        assert crew.repair() is None
        print('PASS paired keypads use local result, no repair for mushroom timer')
        near = dict(x=3., y=0., room=6, reachable=False)
        far = dict(x=6., y=0., room=8, reachable=False)
        v.update(player=1, nearby=[], alarms=[dict(system=8, stops=[near, far], remaining=26)])
        assert crew.repair().number == 1
        helper = dict(x=6., y=.2, visible=True)
        v['nearby'] = [helper]
        assert crew.repair().number == 0
        helper['visible'] = False
        assert crew.repair().number == 1
        v['nearby'] = []
        near['reachable'] = True
        v['alarms'][0]['remaining'] = 5
        assert crew.repair().kind == 'repair' and crew.repair().number == 0
        print('PASS O2 split, visible help, hidden-helper isolation, immediate reachable console')
        # Distant crew back up a persistent public outage. A newly
        # observed outage must start a new timer even on the same system.
        for system in (7, 14):
            room, crew = sample('Crewmate'), Player('b', desk)
            v = room['view']
            v.update(player=1, nearby=[])
            crew.step(room)
            alert = dict(system=system, stops=[dict(room=system, x=11., y=0., reachable=False)],
                         state=-1, remaining=0.)
            def observe(tick, alerts):
                v.update(tick=tick, alarms=alerts, revision=v['revision'] + 1)
                crew.step(room)
                return crew.repair()
            assert observe(9000, [alert]) is None
            assert observe(18199, [alert]) is None
            route = observe(18200, [alert])
            assert route.kind == 'to_alarm' and route.target == system
            assert observe(19500, []) is None
            assert observe(22000, [alert]) is None
            if system == 14:
                alert['keypad'] = True
                alert['stops'][0]['id'] = 1
                alert['stops'].append(dict(room=6, id=0, x=15., y=2., reachable=False))
                assert observe(24924, [alert]) is None
                assert observe(24925, [alert]).kind == 'to_alarm'
                alert['stops'].pop()
            crew.s['restricted'] = system
            assert observe(37000, [alert]) is None
            crew.s['restricted'] = 0
            v['dead'] = True
            assert observe(38000, [alert]) is None
        first = Player('b', desk)
        room = sample('Impostor')
        v = room['view']
        first.step(room)
        v.update(tick=9000, revision=2)
        assert first.step(room).kind == 'kill'
        v['nearby'][0]['ally'] = True
        v.update(tick=9500, revision=3)
        act = first.step(room)
        assert not act or act.kind != 'kill'
        prior = first.book
        v['powers'].update(role='Crewmate', modifiers=['Charmed'], kill=False)
        v.update(tick=10000, revision=4, life=2)
        first.step(room)
        assert first.book is not prior and first.objective.allegiance == 'cultist'
        room['paused'] = True
        assert first.step(room) is None
        for mod in ('Entombed', 'Allergic', 'Sleep', 'Asthmatic', 'Rookie', 'Trainee'):
            hazard = Player('b', desk)
            room = sample('Impostor' if mod == 'Rookie' else 'Crewmate', mod)
            v = room['view']
            signals = v['activity']['details']['signals']
            hazard.step(room)
            v.update(tick=8000, revision=2)
            if mod == 'Entombed':
                signals['restricted'] = 2
                v['walk']['evacuate'] = True
                act = hazard.step(room)
                assert act.kind == 'roam' and act.target == 17
            elif mod == 'Allergic':
                signals['cues'] = ['allergy']
                assert hazard.step(room).kind == 'roam'
            elif mod == 'Sleep':
                v.update(nearby=[], walk=None, alarms=[dict(system=7)])
                assert hazard.step(room) is None
            elif mod == 'Asthmatic':
                signals['hold'] = True
                assert hazard.step(room) is None
                signals['hold'] = False
                v.update(tick=9500, revision=3)
                assert hazard.step(room) is not None
            else:
                act = hazard.step(room)
                assert not act or act.kind not in ('kill', 'pet', 'vent', 'shift', 'sabotage')
        # No privileged "killer" or "intended victim" fields in these views.
        for count in (1, 2):
            room, a = sample('Vengeance'), Player('b', desk)
            v = room['view']
            who = v['nearby'][0]
            if count == 2:
                v['nearby'].append(dict(who, id=3))
            a.step(room)
            v.update(tick=v['tick'] + 450, revision=2, x=5., nearby=[])
            v['activity']['details']['signals']['cues'] = ['revenge-window']
            a.step(room)
            v.update(tick=v['tick'] + 800, revision=3, nearby=[dict(who, x=5.8)])
            act = a.step(room)
            assert (act and act.kind == 'kill' and act.target == who['id']) == (count == 1)
        for vertical, expected in ((.01, 2), (.2, 0)):
            room, a = sample('Sniper'), Player('b', desk)
            v = room['view']
            v['powers'].update(basis='Phantom')
            v['nearby'][0].update(distance=3., x=3.)
            a.step(room)
            v.update(tick=12000, revision=2)
            aim = a.step(room)
            assert aim.kind == 'pet' and aim.number == 1
            a.queued(aim, 1)
            room['events'] = [dict(id=1, action=1, outcome='sent', kind=aim.kind, detail='', tick=12001)]
            v['activity']['details']['signals']['cues'] = ['sight-aligned']
            v['nearby'][0]['distance'] = 2.5
            v.update(tick=14000, revision=3, x=.5, y=vertical)
            act = a.step(room)
            assert act.number == expected and (act.kind == 'pet') == bool(expected)
        print('PASS %s profiles, %s modifiers, %s predicates reached, ally exclusion, conversion and pause' %
              (len(ROLES),len(MODIFIERS),len(conditions)))
    finally:
        assert desk.close()


def meeting_highlights(desk):
    """Only the actor who saw an unambiguous live row may remember its tint."""
    from private_decisions import Choice, Question
    from private_deliberation import Deliberation
    from private_language import Audience
    import json

    def read(highlight, own='Crewmate', **target):
        actor, room = Player('b', desk), sample(own)
        actor.step(room)
        v = room['view']
        room['phase'] = 'meeting'
        v.update(meeting=frame()['view']['meeting'], nearby=[], life=2, revision=2, tick=26000)
        row = v['meeting']['players'][2]
        row.update(target)
        cues = v['activity']['details']['signals']
        if highlight:
            cues['signs'] = [dict(player=2, title='', marks='', badge='red-name', designated=False,
                                  friendly=False, threat=False, clue='')]
        actor.step(room)
        return actor, room

    def prompts(actor, room):
        context = Deliberation(actor.rng).context(actor.debate, room, False, None)
        choices = tuple(Choice('vote', n, i) for i, n in enumerate(('Red','Blue','Green')))
        result = []
        for vote in (False, True):
            q = Question(Audience.current(room), vote, 1, choices if vote else (), context, 1, 1., 30.)
            result.append(json.loads(q.prompt())['messages'][1]['content'])
        return result

    observed, room = read(True, role='SECRET-OTHER')
    other, control = read(False, role='SECRET-OTHER')
    initial = prompts(observed, room)
    assert 'On your meeting screen: "You saw a red name in this meeting. The name was Green. Cause unknown."' in initial[0]
    assert 'in red on your meeting screen (cause unknown): Green' in initial[1]
    for line, baseline in zip(initial, prompts(other, control)):
        assert 'meeting screen' not in baseline and 'SECRET-OTHER' not in line + baseline
    assert observed.book.suspicions == other.book.suspicions
    assert observed.danger == other.danger and observed.allies == other.allies
    assert observed.council.identified == other.council.identified
    guesser, _ = read(True, 'EvilGuesser')
    guesser.council.identified[2] = 'Medic'
    assert guesser.suspicion(2) < 1 and guesser.council.special(guesser) is None
    guesser.signs[2]['title'] = 'Medic'
    assert guesser.council.special(guesser).kind == 'role_guess'
    guesser.retire()
    v = room['view']
    v['activity']['details']['signals']['signs'] = []
    v.update(revision=3, tick=30500)
    observed.step(room)
    assert all('meeting screen' in p for p in prompts(observed, room))
    v['meeting']['players'][2]['color'] = 5
    v.update(revision=4, tick=30600)
    observed.step(room)
    assert all('meeting screen' not in p for p in prompts(observed, room))
    for hidden in (dict(dead=True), dict(disconnected=True), dict(color=-1), dict(color=1)):
        one, _ = read(True, **hidden)
        assert not one.council.red_names
        one.retire()
    one, second = read(True)
    view = second['view']
    view['activity']['details']['signals']['signs'] = []
    second['phase'] = 'playing'
    view.update(revision=3, tick=41000, life=3, meeting=None)
    one.step(second)
    second['phase'] = 'meeting'
    view.update(revision=4, tick=72000, life=4, meeting=frame()['view']['meeting'])
    one.step(second)
    assert all('meeting screen' not in p for p in prompts(one, second))
    for p in (one, observed, other):
        p.retire()
    print('PASS meeting highlights stay with one recipient, one visible color and one meeting')


def pack_ballots(desk):
    from private_decisions import Question, unpack_ballot
    from private_deliberation import Deliberation
    import json

    def ballot(actor, room):
        debate = actor.debate
        fields = Deliberation(actor.rng).context(debate, room, True, None, voting=True)
        buttons = Deliberation.ballots(debate, room, None, False)
        q = Question(None, True, 1, buttons, fields, 1, 0., 40.)
        system, user = json.loads(q.prompt(compact=True))['messages']
        assert 'SECRET' not in system['content'] + user['content']
        assert 'an innocent' not in system['content']
        return user['content'], q

    for role in ('Jackal', 'Sidekick'):
        player, room = Player('b', desk), sample(role)
        v = room['view']
        v['powers']['faction'] = 'Neutral'
        player.step(room)
        room.update(phase='meeting')
        v.update(tick=30000, revision=2, life=2, meeting=frame()['view']['meeting'], nearby=[])
        other = v['meeting']['players'][2]
        other['role'] = 'SECRET'
        player.step(room)
        original, q = ballot(player, room)
        assert 'together' not in original and 'known allies' not in original
        cues = v['activity']['details']['signals']
        cues['signs'] = [dict(player=2, title='', marks='', badge='friendly', designated=False,
                              friendly=False, threat=False, clue='')]
        v.update(tick=30500, revision=3)
        player.step(room)
        cues['signs'] = []
        v.update(tick=78000, revision=4)
        player.step(room)
        message, current = ballot(player, room)
        assert unpack_ballot(message)['known allies'] == ['Green']
        assert 'You and Green win together.' in message
        assert q.ballot_labels() == current.ballot_labels()
        assert current.selection({'vote_against': 'Green'}) == current.ballot_labels().index('Green')
        other['color'] = 0
        v.update(tick=78100, revision=5)
        player.step(room)
        assert 'together' not in ballot(player, room)[0]
        other['color'] = 2
        v.update(tick=79000, revision=6)
        player.step(room)
        assert 'together' not in ballot(player, room)[0]
        player.retire()
    print('PASS personally seen pack cues survive one overlay, no hidden or ambiguous teammate, all votes legal')


def vent_transitions(desk):
    # Replay the Veteran's 125 ms alarm exit, without any live input.
    room, p = sample('Veteran'), Player('b', desk)
    p.step(room)
    v = room['view']
    v.update(in_vent=True, inside=3, vents=[dict(id=3, links=[5])])
    p.alarm = {7}
    start = p.now = 31000
    assert p.play() is None
    for offset in (125, 1249):
        p.now = start + offset
        assert p.play() is None
    p.now = start + 1250
    p.details['awaiting'] = ['vent']
    assert p.play() is None
    p.details['awaiting'] = []
    assert (p.play().kind, p.play().target) == ('exit_vent', 3)
    # A later visit to the same vent must start a fresh timer.
    v.update(in_vent=False, inside=-1, tick=34000, revision=2)
    p.step(room)
    v.update(in_vent=True, inside=3)
    p.alarm = set()
    p.now = 35000
    assert p.play() is None
    p.now = 36849
    assert p.play() is None
    p.now = 36850
    assert p.play().kind == 'exit_vent'
    # Crossing to a different vent has its own arrival delay. The original
    # vent can never be used as a stale exit target.
    v.update(inside=5)
    assert p.play() is None
    p.alarm = {3}
    p.now += 449
    assert p.play() is None
    p.now += 1
    assert p.play().target == 5
    v.update(inside=-1)
    assert p.play() is None
    p.retire()
    print('PASS alarms, repeat visits and vent transfer wait for the personal view')


def panel_window(desk):
    # A travel forecast never grants more time for an action. It only helps
    # decide which of several guests to schedule while their hands are busy.
    p, board = Player('b',desk), sample('Crewmate')
    p.step(board)
    p.wait_until = 0
    p.v['tasks'] = [dict(id=2, type=0), dict(id=3, type=5)]
    p.current = dict(kind='task', target=2, number=0, until=p.now+24000)
    scan = p._forecast_window(0)
    assert 8.5 <= scan <= 10.
    p.now += 7500
    assert 0 <= p._forecast_window(0) < 3
    p.current = dict(kind='task', target=3, number=0, until=p.now+24000)
    card = p._forecast_window(0)
    assert 3 < card < scan
    p.current = dict(kind='watch_cams', until=p.now+4200)
    assert p._forecast_window(0) == 4.2
    p.current = dict(kind='roam', until=p.now+12000)
    assert p._forecast_window(0) == 0
    p.v['walk'].update(speed=2.5)
    assert p._forecast_window(5) == 2.
    p.current = dict(kind='to_task', target=3, number=0, until=p.now+10000)
    assert 5 < p._forecast_window(5) <= 2. + card
    p.retire()
    print('PASS scheduling estimates from personal scan, swipe, walk and camera visit')


def busy_station(desk):
    # Only the traveller's direct, current view can nudge a close decision.
    p, board = Player('b', desk), sample('Crewmate')
    v = board['view']
    v['nearby'] = [dict(id=other, color=other, distance=2.1, targetable=True, x=2., y=.0,
                        ally=False, visible=True) for other in (2, 3)]
    p.step(board)
    stage = dict(stage=0, count=1)
    work = dict(type=6)
    stop = dict(room=1, x=2., y=0., reachable=False)
    def weight():
        return p.station_bias(work, stage, stop)
    baseline = weight()
    v['tick'] += 520
    p.now = v['tick']
    p.book.observe(v)
    assert baseline < weight() < baseline + 2.
    stop['reachable'] = True
    assert weight() == baseline
    stop.update(x=6., reachable=False)
    assert weight() == baseline
    stop.update(x=2.)
    v['nearby'][1]['visible'] = False
    v['tick'] += 110
    p.now = v['tick']
    p.book.observe(v)
    assert weight() == baseline
    v['nearby'][1]['visible'] = True
    v['tick'] += 620
    p.now = v['tick']
    p.book.observe(v)
    assert weight() == baseline  # fresh contact has no velocity yet
    v['tick'] += 510
    p.now = v['tick']
    p.book.observe(v)
    assert weight() > baseline
    p.now += 10
    assert weight() == baseline  # the previous view no longer counts
    p.retire()
    print('PASS nearby occupied task station, reachable work, passing, hidden and stale contacts')


def field_decisions(desk):
    from private_social import Decision
    worker, board = Player('b', desk), sample('Crewmate')
    worker.step(board)
    v = board['view']
    v['area'] = 'Hallway'
    v['tasks'] = [dict(id=9, done=False, stops=[dict(room=1, reachable=False),
                                               dict(room=7, reachable=True)])]
    progress = dict(id=9, stage=3, stop=1)
    v['activity']['details']['tasks'] = [progress]
    assert not worker._workplace(Decision('task', 9, 0))
    worker.queued(Decision('task', 9, 3), 1)
    progress.update(stage=4, stop=0)
    v['tasks'].clear()
    assert not worker.book.last_work
    worker._consume([dict(id=1, action=1, outcome='confirmed', kind='task', detail='', tick=1500)])
    assert worker.book.last_work == (1500, 'Electrical', 'task')
    assert worker.book.memory.events[-1] == (1500, 'task done by Electrical')
    assert worker.book.memory.context(1700)['events'][-1].endswith('task done by Electrical')
    v['alarms'] = [dict(system=8, stops=[dict(room=8, reachable=False), dict(room=6, reachable=True)])]
    assert not worker._workplace(Decision('repair', 8, 0))
    worker.queued(Decision('repair', 8, 1), 2)
    v['alarms'].clear()
    worker._consume([dict(id=2, action=2, outcome='confirmed', kind='repair', detail='', tick=1600)])
    assert worker.book.last_work == (1600, 'Admin', 'oxygen repair')
    assert worker.book.memory.events[-1] == (1600, 'oxygen repair done by Admin')
    assert list(worker.book.completed_tasks) == [(1500, 'Electrical', 'task')]
    for n, kind in enumerate(('task', 'repair'), 3):
        worker.queued(Decision(kind, 9, 0), n)
        worker._consume([dict(id=n, action=n, outcome='confirmed', kind=kind, detail='', tick=2000+n)])
        assert worker.book.last_work == (2000+n, '', kind)
        assert worker.book.memory.events[-1][1] == kind + ' done'
    v['tasks'] = [dict(id=31, type=5, done=False, stops=[dict(room=6, reachable=True)])]
    v['activity']['details']['tasks'] = [dict(id=31, stage=0, stop=0)]
    worker.queued(Decision('task', 31, 0), 15)
    v['tasks'].clear()
    assert worker.book.last_work == (2004, '', 'repair')
    worker._consume([dict(id=5, action=15, outcome='confirmed', kind='task', detail='own-completion', tick=2100)])
    assert worker.book.last_work == (2100, 'Admin', 'card swipe')
    assert worker.book.completed_tasks[-1] == worker.book.last_work
    assert len(worker.book.completed_tasks) == 3
    assert worker.book.memory.events[-1] == (2100, 'card swipe done by Admin')
    worker.debate.names = {2: 'Green'}
    worker.book.memory.meeting = 1
    worker.debate.sent_vote = True
    worker.queued(Decision('vote', 2), 5)
    assert not worker.debate.confirmed_vote and worker.book.memory.my_ballot is None
    worker._consume([dict(id=6, action=5, outcome='confirmed', kind='vote', detail='', tick=2400)])
    assert worker.debate.confirmed_vote == 'Green'
    assert worker.book.memory.my_ballot == (1, 'Green')
    # Only real posts are counted. The aggregate may not include chat or labels.
    worker.debate.names[worker.key[-1]] = 'Blue'
    worker.book.memory.public('Brown', 'I was on the other side')
    stats = worker.language.decisions.stats
    before = stats.copy()
    for j, status in enumerate(('cancelled', 'confirmed'), 7):
        worker.queued(Decision('chat', text='i was nearby, Red. Why Blue?'), j)
        worker._consume([dict(id=j, action=j, outcome=status, kind='chat', detail='', tick=2500+j)])
        if status == 'cancelled':
            assert before == stats
    assert dict(stats-before) == dict(own_posts_confirmed=1, post_other_color=1,
        post_self_color=1, post_question_mark=1, post_i_was=1, post_same_opening=1)
    worker.book.memory.begin_meeting()
    worker.queued(Decision('chat', text='I was at the panel.'), 9)
    worker._consume([dict(id=9, action=9, outcome='confirmed', kind='chat', detail='', tick=2600)])
    assert (stats-before)['post_same_opening'] == 1 and (stats-before)['post_i_was'] == 2
    v['alarms'] = [dict(system=7, stops=[dict(room=7, reachable=True)])]
    worker.queued(Decision('repair', 7, 0), 10)
    assert worker.pending[10].work == 'lights repair'
    worker._consume([dict(id=10, action=10, outcome='cancelled', kind='repair', detail='phase', tick=2700)])
    assert worker.book.last_work == (2100, 'Admin', 'card swipe')
    v['alarms'][0]['stops'][0]['reachable'] = False
    worker.queued(Decision('repair', 7, 0), 11)
    assert not worker.pending[11].work and not worker.pending[11].workplace
    worker._consume([dict(id=11, action=11, outcome='confirmed', kind='repair', detail='', tick=2800)])
    assert worker.book.last_work == (2800, '', 'repair')
    worker.retire()
    print('PASS work accounts retain the selected panel across updates and omit unknown rooms')
    witness, view = Player('b', desk), sample('Crewmate')
    witness.step(view)
    view['view'].update(tick=21000, revision=2, bodies=[
        dict(index=6, color=10, x=.1, y=0., reachable=True),
        dict(index=8, color=15, x=1., y=0., reachable=True)])
    witness.step(view)
    witness.queued(Decision('report', 6), 1)
    assert witness.book.report == (21000, 'Cafeteria', 'Cyan')
    later = dict(view['view'], tick=21150, bodies=[
        dict(index=9, color=3, x=1.1, y=0., reachable=True)])
    witness.book.observe(later)
    assert witness.book.report == (21150, 'Cafeteria', 'Pink')
    witness._consume([dict(id=1, action=1, outcome='confirmed', kind='report',
                           detail='reporter', tick=21200)])
    assert witness.book.report == (21000, 'Cafeteria', 'Cyan')
    witness.queued(Decision('report', 8), 2)
    witness.book.report = later['tick'], 'Cafeteria', 'Pink'
    witness._consume([dict(id=2, action=2, outcome='cancelled', kind='report',
                           detail='phase', tick=21250)])
    assert witness.book.report == (21150, 'Cafeteria', 'Pink')
    print('PASS a confirmed report keeps the selected body across a later sighting')
    # When the HUD closes before exile, the scene underneath can still
    # contain an ejected player. No view, action or contact is acquired.
    wait = sample('Crewmate')
    player = Player('b', desk)
    player.step(wait)
    wait.update(phase='meeting', status='transition')
    wait['view'].update(tick=22000, revision=2, nearby=[
        dict(id=2, color=3, distance=.8, targetable=True, x=.8, y=.0, ally=False)])
    assert player.step(wait) is None
    assert player.book.last_tick == 1000 and 'Pink' not in player.book.memory.contacts
    wait.update(phase='playing', status='playing')
    wait['view'].update(tick=28500, revision=3, nearby=[])
    player.step(wait)
    assert player.book.last_tick == 28500 and 'Pink' not in player.book.memory.contacts
    print('PASS ejection frames do not enter a guest notebook, fresh play resumes')
    for name in ('BountyHunter', 'HeadHunter'):
        f, p = sample(name), Player('b', desk)
        v = f['view']
        v['powers']['faction'] = 'Impostor'
        target = v['nearby'][0]
        v['activity']['details']['signals']['signs'] = [
            dict(player=2, title='', marks='', badge='designated', designated=True, friendly=False,
                 threat=False, clue='')]
        hidden = dict(target, id=-1, targetable=False)
        v['nearby'].append(hidden)
        p.step(f)
        v.update(revision=2, tick=54000)
        p.step(f)
        assert p.marked == {2} and not p.safe_opportunity(2)
        assert p.power() is None
        v.update(revision=3, tick=54300, nearby=[target])
        action = p.step(f)
        assert action.kind == 'kill' and action.target == 2
        p.queued(action, 1)
        f['events'] = [dict(id=1, action=1, outcome='sent', kind='kill', detail='', tick=54301),
                       dict(id=2, action=1, outcome='confirmed', kind='kill', detail='observed', tick=54350)]
        v.update(revision=4, tick=54500, nearby=[])
        assert p.step(f).kind == 'roam' and p.breakaway == 54350
        p.retire()
    for name in ('Medic', 'Bodyguard'):
        f, p = sample(name), Player('b', desk)
        v = f['view']
        near = dict(v['nearby'][0], x=-.8)
        v['nearby'] = [near, dict(near, id=3, x=1.3, distance=1.3), dict(near, id=4, x=2.6, distance=2.6)]
        p.step(f)
        p.book.suspicions[4] = 3.5
        v.update(revision=2, tick=14800)
        d = p.step(f)
        assert d.target == 3 and d.kind == ('follow' if name == 'Bodyguard' else 'kill'), (name, d)
        p.retire()
    for name in ('Sheriff', 'Vigilante'):
        f, p = sample(name), Player('b', desk)
        p.step(f)
        p.book.guesses[2] = 4.
        p.good.add(2)
        assert p.power() is None
        p.good.clear()
        assert p.power().target == 2
        p.retire()
    print('PASS marked pursuit, witness restraint, confirmed escape, protective priority and friendly exclusion')


if __name__ == '__main__':
    smoke()
