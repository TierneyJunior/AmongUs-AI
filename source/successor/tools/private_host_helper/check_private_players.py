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


def smoke():
    desk = LanguageDesk()
    conditions = set()
    try:
        field_decisions(desk)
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
        actor.sabotaged, actor.last_disruption = 2, 7
        assert actor.divert().target == 8
        v['x'] = 4.
        assert actor.divert().target == 3
        actor.last_disruption = 3
        assert actor.divert().target == 8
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
        print('PASS 441 profiles, 112 modifiers, %s predicates reached, ally exclusion, conversion and pause' %
              len(conditions))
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
    assert worker.book.last_work == (1600, 'Admin', 'repair')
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
    assert worker.book.memory.events[-1] == (2100, 'card swipe done by Admin')
    worker.debate.names = {2: 'Green'}
    worker.debate.sent_vote = True
    worker.queued(Decision('vote', 2), 5)
    assert not worker.debate.confirmed_vote
    worker._consume([dict(id=6, action=5, outcome='confirmed', kind='vote', detail='', tick=2400)])
    assert worker.debate.confirmed_vote == 'Green'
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
    print('PASS two visible bodies, account follows the one actually selected')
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
