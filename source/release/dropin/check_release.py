"""No game launch. Test the signed-off layout using its own runtimes and synthetic personal views."""
from pathlib import Path
import json
import os
import shutil
import subprocess
import sys
import time
from queue import Queue
from threading import Event
from types import SimpleNamespace
from unittest.mock import patch

HERE = Path(__file__).resolve().parent


def require(ok, message):
    if not ok:
        raise AssertionError(message)


def rejects(action, error=ValueError):
    try:
        action()
    except error:
        return
    raise AssertionError('Unexpected acceptance')


def check_build(work):
    sys.path.insert(0, str(HERE))
    import pack
    root = work/'Install'
    base = root/'EHR-AI'
    table = pack.verify_install(root)
    model_length = pack.ASSETS[pack.MODEL]['bytes']
    check = (HERE/'DropIn.cs').read_text('utf8')
    require('Engine/' + pack.MODEL in check and f'{model_length:_}' in check and
            (base/'Engine'/pack.MODEL).stat().st_size == model_length, 'Embedded model version and size')
    require((work/pack.NAME).stat().st_size < (2 << 30), 'Windows download exceeds one asset')
    report = json.loads((work/'package.json').read_bytes())
    require(report['archive'] == pack.digest(work/pack.NAME), 'Outer ZIP')
    require(report['files'] == len(table) and report['publicReleaseAdmitted'] is False, 'Receipt')
    require((base/'Payload.sha256').read_bytes() in (root/pack.PLUGIN).read_bytes(), 'Missing bound ledger')
    title = (HERE/'Title.cs').read_text('utf8') + (HERE/'TitleRail.cs').read_text('utf8')
    project = 'https://github.com/TierneyJunior/AmongUs-AI'
    require(title.count('https://') == title.count('OpenURL(') == 1 and
            'const string ProjectUrl = "' + project + '";' in title and
            project in (base/'Read me.txt').read_text('utf8') and
            project.encode('utf-16-le') in (root/pack.PLUGIN).read_bytes() and
            not any(s in title for s in ('BeginLocal(', 'Process.Start', 'BackgroundTexture', 'SetOnline(', 'SignInStatus', 'OpenOnlineMenu(')), 'Title link or unexpected startup')
    require('Setup.cmd' not in (base/'Read me.txt').read_text('utf8') and
            'tkinter' not in (base/'attach.py').read_text('utf8').replace("'tkinter' in sys.modules",''),
            'External player flow')
    # Do not edit even the test installation. Present a damaged inventory in memory.
    for key in ('EHR-AI/attach.py', 'EHR-AI/Engine/Python/python.exe', 'EHR-AI/Engine/'+pack.MODEL,
                'EHR-AI/Runtime/kit.json', 'EHR-AI/Engine/Net/host/fxr/8.0.34/hostfxr.dll'):
        require(key in table, 'Runtime component missing')
        for missing in (True,False):
            changed = dict(table)
            if missing:
                del changed[key]
            else:
                changed[key] = 'f'*64
            with patch.object(pack, 'files', return_value=changed):
                rejects(lambda: pack.verify_install(root))
    for key in ('EHR-AI/Engine/side.py','EHR-AI/engine/python/PYTHON.exe'):
        with patch.object(pack,'files',return_value={**table, key:'0'*64}):
            rejects(lambda: pack.verify_install(root))
    print('Passed 12 damaged, missing, extra or colliding inventory cases',flush=True)
    env = {k:os.environ[k] for k in ('SystemRoot','WINDIR','SystemDrive','TEMP','TMP','LOCALAPPDATA',
                                          'USERPROFILE','APPDATA','ProgramData','HOMEDRIVE','HOMEPATH') if k in os.environ}
    py = base/'Engine/Python/python.exe'
    net = base/'Engine/Net'
    env.update(PATH=os.pathsep.join(map(str,(net, Path(os.environ['SystemRoot'])/'System32',py.parent))),
               DOTNET_MULTILEVEL_LOOKUP='0', DOTNET_ROOT=str(net), DOTNET_CLI_TELEMETRY_OPTOUT='1')
    def run(args, timeout):
        return subprocess.run([py,'-I','-S','-B','-X','utf8',*args],env=env,cwd=base,
                              timeout=timeout,check=True)
    run([base/'attach.py','--validate'],75)
    run([Path(__file__).resolve(),'--runtime',base],120)
    require(table == pack.verify_install(root),'Tests must leave the player package intact')


def check_runtime(base):
    require(Path(sys.executable).resolve() == base/'Engine/Python/python.exe' and
            Path(shutil.which('dotnet')) == base/'Engine/Net/dotnet.exe' and
            shutil.which('ollama') is None and shutil.which('py') is None,'Environment isolation')
    sys.path.insert(0, str(base))
    import attach
    receipt = json.loads((base/'install.json').read_bytes())
    rejects(lambda: attach.verify('0'*64,game=False))
    rejects(lambda: attach.verify(receipt['payload']), LookupError)
    attach.verify(receipt['payload'], game=False)
    from private_engine import Engine, BUILTIN, MODEL, cpu_budget, value_grammar, values
    require((base/'Engine'/MODEL).is_file(), 'Model not found')
    require(values({'message':{'content':'where was it?|Next: check cams'},'finish_reason':'stop'},
                   'discussion') == {'reply':'where was it?','plan':'check cams'}, 'Private note')
    rejects(lambda: values({'message':{'content':'where was it | check cams'}, 'finish_reason':'stop'},
                           'discussion'))
    require(values({'message':{'content':'who else?|Next: go to ' + 'x'*42},'finish_reason':'stop'},
                   'discussion') == {'reply':'who else?','plan':None}, 'Incomplete private note')
    rejects(lambda: values({'message':{'content':'find bro'}, 'finish_reason':'length'}, 'reply'))
    rejects(lambda: values({'message':{'content':'fake|a|b'}, 'finish_reason':'stop'}, 'discussion'))
    require(cpu_budget(12,63,6)==(3,51), 'Separate stock game and model cores')
    require(cpu_budget(12,63,6,True)==(1,0) and cpu_budget(3,63,6)==(1,0), 'Keep custom CPU policies')
    require(cpu_budget(12,15,4)==(1,0) and cpu_budget(63,63,6)==(3,0), 'Small or unrestricted host')
    for n in range(1,65):
        group = (1 << n)-1
        for got in (0,1,3,7,12,15,group):
            threads, other = cpu_budget(got, group, n)
            require(1<=threads<=4 and other & ~group == 0 and other & got == 0 and
                    (not other or other.bit_count()>threads), 'Respect CPU group and model limit')
    from private_models import badge, origin, voice_options
    from private_language import LanguageDesk
    from private_voice import original, voice_prompt, utterance, FilteredLine, TEAM
    from private_orbit import Orbit, SEATS
    from private_match import Journal, LiveCrew, RoomClosed, IndependentRuntimeError
    from private_ingame import fields, selection, recap, STATUS, RECAP
    from shared_model_scheduler import ActorMemory, Scope
    from private_decisions import Choice, Question
    from private_destinations import _route_prompt, Intro, Trip, Context, DestinationDesk, Option, Proposal, resolve
    from private_lobby import suit
    import game_session
    import private_studio
    import private_language
    config = attach.settings('01234501234501','0')
    require(len(config['styles'])==14 and not config['remember'] and not config['replay'],'Privacy defaults')
    require(attach.settings('1'*14,'3')['replay'],'Opt-in')
    rejects(lambda: attach.settings('9'*14,'1'))
    rejects(lambda: attach.settings('1'*13,'2'))
    rejects(lambda: attach.settings('1'*14,'7'))
    require(not private_studio.WATCH and not private_studio.KEYS and not private_studio.LIMIT, 'No provider')
    require(BUILTIN not in voice_options({BUILTIN:'0'*64}), 'Private model alias')
    require(badge(BUILTIN)=='Built-in Qwen' and origin(BUILTIN)=='qwen', 'Voice label')
    context = {'you':'EHRAI01','suit':suit({'color':4}),'players':4,
               'public chat':['Blue: who wants to play again?']}
    require(context['suit']=='Orange','Suit mapping')
    for line in ("Hey I'm Blue! Ready to play!",'Blue here','i am brown','My color is cyan'):
        require(not original(line,context,lobby=True), 'Wrong self ID')
    for line in ("I'm Orange",'yo blue what map','blue you ready'):
        require(original(line,context,lobby=True),'Ordinary lobby speech')
    require(original("I'm Blue",context,lobby=False),'Meeting bluff')
    speaker = {'you':'Orange'}
    require(original("I'm Blue",speaker) and original('I saw Blue here.',speaker) and
            not original('Blue here.',speaker),'Allow bluffs without changing speakers')
    rejects(lambda: utterance({'reply':"We're back! 6 people in the lobby. 6 people in the lobby."},
                               lobby=True), FilteredLine)
    require(utterance({'reply':'Who went left? Who went right?'})=='Who went left? Who went right?',
            'Keep distinct questions')
    # A validated close beats a same-frame transport loss. An unexplained
    # group loss or a different host remains an error.
    def leave(confirmed):
        log = SimpleNamespace(observe=lambda f:None, record=lambda *args, **kwargs:None)
        crew = SimpleNamespace(owned=('a','b'), log=log, language=SimpleNamespace(lobby=log),
                               link_losses={'a':time.monotonic()})
        f = dict(slot='b',phase='meeting',fault='transport-RemoteDisconnected',
                 lost_host=confirmed,events=[dict(kind='room',outcome='closed')] if confirmed else [])
        LiveCrew.capture(crew,f)
    rejects(lambda:leave(True), RoomClosed)
    rejects(lambda:leave(False), IndependentRuntimeError)
    forecast = Trip(Intro('offline',SEATS[0],'one',1,1),(),(0.,0.),(),5.,1,sent=0.)
    fast = DestinationDesk(None,time.monotonic)
    local = DestinationDesk(None,time.monotonic,embedded=True)
    require(fast.stale(forecast,5.) and not local.stale(forecast,5.) and local.stale(forecast,6.3),
            'A longer lease still needs a fresh observation')
    # The runner may take up to twelve seconds to answer while walking.
    # Fresh observations cannot extend that deadline indefinitely.
    forecast.seen = 12.
    require(local.inference_limit == 12. and not local.stale(forecast,12.) and
            local.stale(forecast,12.001), 'Bound the local forecast with a fresh view')
    forecast.ready = 11.9
    forecast.seen = 18.
    require(not local.stale(forecast,18.) and local.stale(forecast,18.001),
            'A completed forecast also expires while waiting for the next turn')
    storage = Option('roam',1,0,0,1,-1.,-15.)
    require(resolve(Proposal('Clean vent at Navigation','Storage'),[storage]) is None,
            'Contradictory task destination')
    require(resolve(Proposal('Look around','Storage'),[storage]) is storage,
            'Free goal with a valid destination')
    room = (4,15,0,7,1)
    row = SimpleNamespace(stats={2:{'guest-001':{'chat.confirmed':2,'vote.confirmed':1,'task.sent':90},
                                      'guest-002':{'chat.confirmed':15}}},
                          results={2:{'guest-001':'finished'}})
    summary = Journal.debrief(row)
    require(summary==(2,1,0,2,1,0,1,0,0,0),'Only completed and confirmed')
    state = dict(stage='paused',lobby=True,debrief=summary, controls={'brain_mask':17}, slots={})
    op = SimpleNamespace(current=state, stop=Event(), interrupt=Event(), executing=Event(), commands=Queue())
    require(RECAP.unpack(recap(state,room))==summary and RECAP.unpack(recap(state,None))==(0,)*10,
            'Lobby-only summary')
    require(64+STATUS.size+RECAP.size==272,'Shared lane size')
    require(selection(op,9,4,room,7)=='language '+BUILTIN and selection(op,9,1,room,7) is None and
            selection(op,9,4,room,8) is None,'Stale and unavailable mode rejection')
    print('Passed portable runtime, preferences, personal chat, role-free debrief and command checks',flush=True)
    if min(game_session.memory()) < 3584 << 20:
        raise RuntimeError('Free more memory for the CPU rehearsal')
    engine = Engine(base/'Engine')
    def audit(event,args):
        if event == 'socket.connect':
            require(args[1]==('127.0.0.1',engine.port),'External connection in built-in mode')
    sys.addaudithook(audit)
    desk = process = None
    evidence = {}
    try:
        started = time.monotonic()
        engine.start()
        process = engine.process
        mode, threads = engine.layout
        require(mode in ('separate','inherited') and 1<=threads<=4,'Runner CPU layout')
        evidence['startup_ms'] = round(1000*(time.monotonic()-started))
        orbit = Orbit({},engine=engine,crew_config=config)
        with patch.object(private_language,'inventory',side_effect=AssertionError('Unexpected Ollama lookup')):
            desk = LanguageDesk(BUILTIN,installed={},orbit=orbit,memory=game_session.memory)
            require(len(desk.workers)==1 and desk.controls()['brain_mask']==17, 'One bounded scheduler')
            status = fields(dict(state,controls=desk.controls(),model=desk.status()),room,False,7200,False)
            require(status[0]==3 and status[10]==4 and status[17]==17 and status[18]==1,'Built-in mode display')
            meeting = {'you':'Orange','meeting':1,'planning':True,'last position':'Admin',
                       'last work':'Swipe card','you reported':'Brown in Admin',
                       'question':'orange where was the body?', 'asked by':'Red',
                       'public chat':['Blue: anyone see anything?', 'Red: orange where was the body?'],
                       'I saw':['Blue in Admin 2s ago','White in Storage 7s ago'],
                       'events':['Pink left Storage','Comms repaired'],'private objective':TEAM['crew']}
            labels = ('Red','Blue','Green','Pink','Orange','Yellow','White','Purple','Black','Cyan',
                      'Lime','Maroon','Rose','Gray','Skip')
            ballot = Question(None,True,1,tuple(Choice('vote',s) for s in labels),meeting,1.,0.,100.)
            def buttons(q):
                return json.loads(q.prompt(embedded=True))['schema']['properties']['vote_against']['enum']
            require(buttons(ballot)==list(labels) and 'Brown' not in buttons(ballot), 'Visible ballot only')
            reported = Question(None,True,1,ballot.options,dict(meeting,meeting='report by Orange'),1.,0.,100.)
            require('Orange reported a body' in reported.prompt(embedded=True).decode('utf8')
                    and buttons(reported)==buttons(ballot), 'Public report does not change the ballot')
            rejects(lambda: ballot.selection({'vote_against':'Brown'}))
            waiting = Question(None,True,1,(Choice('vote','Orange'), Choice('vote','Blue'), Choice('wait','')),
                               dict(meeting, **{'public chat':['Blue: Ballot: Brown, Skip']}),1.,0.,100.)
            require(value_grammar(json.loads(waiting.prompt(embedded=True))['schema'])[0]=='ballot',
                    'Owned model uses only complete votes')
            require(value_grammar(json.loads(voice_prompt(meeting,embedded=True))['schema'])[0]=='discussion',
                    'One unpacked chat with a separate optional move')
            require(buttons(waiting)==['Orange','Blue',''], 'Legal self vote, optional delay, untrusted chat')
            require('enum' not in json.dumps(json.loads(voice_prompt(meeting,embedded=True))['schema']),
                    'No scripted dialogue or goal')
            route = {'location':'Storage','win':TEAM['crew'],'already going to':'Admin',
                     'your tasks':['Swipe card at Admin','Upload at Navigation','Fix wiring at Electrical'],
                     'in sight':['Blue','White'],'observations':['White heading to Storage'],
                     'recent':['Cafeteria','Weapons'],'device':'Security cameras'}
            rooms = (('Office','15'),('Greenhouse','22'),('Admin','56'),('Comms','3'),('Locker Room','9'))
            quiz = Trip(Context('offline', SEATS[5], 'one', 1, 1, 5, 1, (), 0, ship='MIRA HQ',
                                quiz=('What is eight times seven?', rooms)), (), (0.,0.), (), 0., 1)
            jobs = [('lobby',voice_prompt(context,lobby=True,embedded=True),'reply'),
                    ('intro',Intro('offline',SEATS[1],'one',1,1).prompt(embedded=True),'goal'),
                    ('move',_route_prompt(route,embedded=True),'goal'),
                    ('meeting',voice_prompt(meeting,embedded=True),'reply'),
                    ('ballot',ballot.prompt(embedded=True),'vote_against'),
                    ('quiz',quiz.prompt(embedded=True),'quiz_letter')]
            require(desk.routes.embedded and desk.decisions.embedded and desk.lobby.embedded,
                    'Built-in prompt mode')
            for i,(kind,prompt,field) in enumerate(jobs):
                worker=desk.worker
                before = time.monotonic()
                owner = worker.register(Scope('offline','1-1',SEATS[i]+'-one-1'))
                budget = (desk.routes.inference_limit if kind in ('move','intro') else
                          private_language.MEETING_SECONDS if kind=='meeting' else 9.5)
                submitted = worker.submit(owner,1,ActorMemory(owner,prompt),deadline=before+budget)
                require(submitted.ticket is not None,'No '+kind+' ticket')
                result = None
                while result is None and time.monotonic()-before<budget+.7:
                    time.sleep(.04)
                    result = worker.take(submitted.ticket)
                require(result is not None and result.status=='accepted' and result.owner is owner,
                        kind+' inference '+str(getattr(result,'status','timeout')))
                data = json.loads(result.data)
                require(field in data and type(data[field]) is str,kind+' structured result')
                if kind=='quiz':
                    quiz.receive(data,True)
                    require(quiz.proposal.destination in dict(rooms), 'Quiz answer reaches a room')
                    evidence['quiz_correct']=quiz.proposal.destination=='Admin'
                if kind=='ballot':
                    require(0<=ballot.selection(data)<len(labels),'Ballot labels')
                if kind=='meeting':
                    require(set(data)=={'reply','plan'} and
                            (data['plan'] is None or type(data['plan']) is str) and '|' not in data['reply'],
                            'Private and public fields')
                if kind in ('move','intro'):
                    require(set(data)=={'goal'}, 'Open travel goal')
                worker.invalidate(owner)
                evidence[kind+'_ms']=round(1000*(time.monotonic()-before))
            require('tkinter' not in sys.modules,'Unexpected UI')
    finally:
        drained = desk is None or desk.close()
        engine.close()
    require(drained and process.poll() is not None,'Owned model shutdown')
    rejects(engine.check)
    print('Passed 6 real CPU inference requests and shutdown',json.dumps(evidence),flush=True)


if __name__=='__main__':
    if len(sys.argv)==2:
        check_build(Path(sys.argv[1]).resolve(strict=True))
    elif len(sys.argv)==3 and sys.argv[1]=='--runtime':
        check_runtime(Path(sys.argv[2]).resolve(strict=True))
    else:
        raise ValueError('Provide the package build directory')
