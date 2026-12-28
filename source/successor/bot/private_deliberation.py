"""One meeting participant. Free public speech and private intentions, with a live ballot."""
from __future__ import annotations

import re
from private_decisions import Choice, Question
from private_language import Audience, PACING
from private_memory import COLORS, alarm_name, called_color, called_name, subjects
from private_voice import mission, plain, rooms
from private_destinations import PASSAGES
import private_maps as maps


STATED = re.compile(r"\b(?:i(?:'m| am)? (?:voting|voted|vote|lean(?:ing)?|(?:would |will )?(?:vote|skip))|my vote)\b", re.I)
ACCIDENT = re.compile(r'\b(?:kill(?:ed|er)?|dead|died|death|body|the hit|the report|victim)\b', re.I)


def me_report(context, line):
    body = context.get('you reported')
    return bool(body and (ACCIDENT.search(line) or
                          body.partition(' down near ')[-1].casefold() in line.casefold()))


class Deliberation:
    def __init__(self, rng):
        self.rng = rng
        self.reset()

    def reset(self):
        self.topic = None
        self.pressure = None
        self.pressure_at = 0.
        self.mentioned = None
        self.mentioned_at = 0.
        self.reacted = set()
        self.next_turn = self.revote = 0.
        self.waited = False
        self.listen_until = 0.
        self.idle_rechecks = 0
        self.revisit_at = None
        self.revisited = False
        self.revisions = 0
        self.previous = -1
        self.choice_source = 'local'
        self.react_after = 0.
        self.role_tried = False

    def hear(self, claim, now, *, me=None):
        self.idle_rechecks = 0
        self.revisit_at = None
        self.revisited = False
        self.listen_until = 0.
        # Anyone can contribute to the public topic. The model sees the
        # actual names and can choose to listen or add its own evidence.
        self.topic = claim if claim.question or claim.accuses or claim.account else None
        # Another post can arrive while this player is thinking. Remember a
        # recent question mentioning us even when it has no room or charge.
        if claim.question and me in claim.names:
            self.mentioned = claim
            self.mentioned_at = now
        # Remember a public assertion about my actions, even if it wasn't
        # worded as an accusation. It creates no exclusive addressee.
        if me in claim.names and (claim.accuses or claim.room and
                re.search(r"\b(?:been|was|saw|stayed|went|stood|standing|left|ran|came|hiding|moved)\b",
                          claim.text, re.I)):
            self.pressure = claim
            self.pressure_at = now
        self.react_after = now + self.rng.uniform(.32, .82)

    def interest(self, mind, context):
        # Account for each guest's own stake in the conversation. Nobody
        # has the floor reserved, including the reporter or a named player.
        weight = 1. / (1 + .65*mind.spoken)
        if context.get('you reported') and 'report' not in self.reacted and not mind.spoken:
            weight += 22.
        if context.get('challenge') or context.get('claimed with me'):
            weight += 18.
        elif mention := context.get('question mentioning me'):
            # In "Brown did you see Blue?" both can contribute. A mention
            # alone shouldn't make Blue as eager to answer as Brown.
            called = called_name(mention.partition(': ')[-1])
            weight += 15. if called and called == context.get('you') else 3. if called else 6.
        # A witness can chime in even when the last line wasn't a question.
        # Score relevance only, never agreement or guilt. Neither an earlier
        # message nor the author's label counts as something this guest saw.
        if chat := context.get('public chat'):
            latest = chat[-1].partition(': ')[-1]
            named = set(plain(latest).split()).intersection(shade.lower() for shade in COLORS)
            lookup = getattr(getattr(mind, 'book', None), 'mentioned_rooms', rooms)
            places = lookup(latest)
            if named or places:
                relevance = 0.
                for observation in (*context.get('I saw', ()), *context.get('my cameras', ())):
                    person = not named.isdisjoint(plain(observation).split())
                    place = bool(places.intersection(lookup(observation)))
                    relevance = max(relevance, 3. * person + 1.75 * place)
                weight += relevance / (1 + .65*mind.spoken)
        if context.get('alibi checks') or context.get('I saw near a body (not proof)'):
            weight += 2.5
        if not mind.spoken and (any(' body at ' in s for s in context.get('my cameras', ())) or
                                any(s.startswith('New since ') for s in context.get('my vitals', ()))):
            weight += 3.
        if context.get('question'):
            words = set(plain(context['question']).split())
            if (words & {'security','camera','cameras','cam','cams'} and context.get('my cameras') or
                    words & {'vitals','tablet'} and context.get('my vitals')):
                weight += 5.
            if words & {'where','what','found','room','body','dead'} and context.get('you reported'):
                weight += 6.
            if any(s.split()[0].casefold() in words for s in context.get('I saw', ())):
                weight += 2.
        return weight

    @staticmethod
    def company(book, query, me):
        # Only use an event on this guest's own timeline. No claim about
        # another player's task, their vision or who can clear whom.
        if me not in query.names:
            return ''
        memory = book.memory
        when = alarm_name(query.text)
        if when and re.search(r'\b(?:when|start|started|went|called|alarm|cut|out|sabo)\b', query.text, re.I):
            if alarm := memory.alarm_places.get(when):
                return memory.by_event(book.last_tick, *alarm, when + ' started')
            return ''
        if book.last_work and re.search(
                r'\b(?:work|task|did|finish|finished|swipe|swiped|card|wires|scan|vouch|confirm)\b',
                query.text, re.I):
            tick, place, task = book.last_work
            if not query.room or query.room == place:
                return memory.by_event(book.last_tick, tick, place, 'I finished ' + task)
        return ''

    def context(self, mind, frame, deceptive, role_vote, *, voting=False):
        b = mind.book
        v, m = frame['view'], frame['view']['meeting']
        me = v['player']
        names = mind.names
        prompts = ([self.topic] if self.topic else []) + list(reversed(mind.current_claims[-2:]))
        if not voting and self.mentioned and self.mentioned not in prompts:
            prompts.append(self.mentioned)
        focus = [names[i] for c in prompts
                 for i in (*self.subjects_of(c, names, me), c.speaker) if names.get(i) and i != me]
        context = b.memory.context(b.last_tick, focus, *subjects(prompts))
        if field := getattr(b, 'field', None):
            context['ship'] = maps.ship(field)
        if not voting and (visit := b.meetup_recall(prompts)):
            context['earlier invitation'] = visit
        # A question about company can bring back a sighting that was
        # crowded out by later encounters. Use only this listener's view.
        if not voting:
            for query in (self.mentioned, self.topic):
                if not query or not query.question:
                    continue
                known = [names[i] for i in self.subjects_of(query, names, me)]
                together = re.search(r'\b(?:alone|solo|with|beside|both|together|pair|else|vouch|'
                                     r'alongside|nearby)\b', query.text, re.I)
                if not together and (known or not re.search(
                        r'\b(?:confirm|anyone|anybody|who)\b', query.text, re.I)):
                    continue
                glimpse = (b.memory.same_view(b.last_tick, known, [query.room] if query.room else ())
                           if known else self.company(b, query, me))
                if glimpse:
                    context['I saw'] = [glimpse, *context.get('I saw', ())[:2]]
                    break
        own = names.get(me, '')
        # Personal strategy and permissions are represented by the objective,
        # never by a full role table or any other player's private state.
        meeting = ('button' if m['emergency'] else 'report') + ' by ' + names.get(mind.reporter, 'unknown')
        alive = {p['id'] for p in m['players'] if not p['dead'] and not p['disconnected']}
        context.update(you=own, meeting=meeting, alive=len(alive),
                       route=[r for _, r in list(b.rooms)[-4:]],
                       remaining=str(max(0, int(m['seconds_left']))) + 's')
        context['private objective'] = mission(v.get('powers'))
        if mind.current_plan:
            context['your private plan'] = mind.current_plan
        colors = [names.get(p['id']) for p in m['players'] if not p['disconnected']]
        known = [names[i] for i in alive if i != me and i in mind.friends and names.get(i)
                 and colors.count(names[i]) == 1]
        if known:
            context['known allies'] = known
            if voting:
                context['teammates'] = [names[i] for i in alive if i in mind.teammates and names.get(i) in known]
        context['last position'] = b.room
        if getattr(mind, 'notes', ()):
            context['personal clues'] = mind.notes
        context['living colors'] = [name for i, name in names.items() if i in alive and name]
        context['dead colors'] = [names[p['id']] for p in m['players'] if p['dead'] and names.get(p['id'])]
        # Roster snapshots are taken during meetings, before exile. The
        # difference can include an ejected player as well as the victim.
        if b.memory.meeting > 1:
            context['out since previous ballot (includes ejections)'] = [
                names[p['id']] for p in m['players'] if p['dead'] and
                p['id'] in b.new_fallen and names.get(p['id'])]
        if not m['emergency'] and b.report and 0 <= b.last_tick-b.report[0] < 22000:
            _, room, shade = b.report
            key = 'you reported' if me == mind.reporter else 'body I saw'
            context[key] = (shade or 'a player') + ' down near ' + room
        if mind.confirmed_vote:
            context['your own cast ballot'] = mind.confirmed_vote
        # Carry the old suit, never its current wearer. A question about
        # the last ballot is not evidence for the new one.
        previous = b.memory.my_ballot
        if not voting and previous and previous[0] == b.memory.meeting - 1:
            for query in (self.mentioned, self.topic):
                if not query or not query.question or not re.search(
                        r'\b(?:votes?|voted|skip|skipped|ballot)\b', query.text, re.I):
                    continue
                if (re.search(r'\b(?:last|earlier|previous|before|prev)\b', query.text, re.I) or
                        not mind.confirmed_vote and re.search(
                            r'\b(?:did|voted|skipped|was|were)\b', query.text, re.I)):
                    context['my vote last meeting'] = previous[1]
                    break
        # All public posts, regardless of who wrote them, are claims.
        # Exclude our own posts from other witnesses' evidence for voting.
        # Split the recalled quote before removing our own messages.
        # Otherwise a four-line prompt silently loses the relevant remark,
        # or displays an old claim as the latest turn.
        public = context.get('public chat', [])
        if len(public) > 4 and not public[-5].startswith(own + ': '):
            context['earlier in chat'] = public[-5]
        context['public chat'] = public[-4:]
        for field in ('public chat', 'earlier meeting'):
            context[field] = [line for line in context.get(field, ()) if not line.startswith(own + ': ')]
        if b.stories and not voting:
            context['you said'] = [line for n,line in b.stories if n == b.memory.meeting][-2:]
            previous = next((line for n,line in reversed(b.stories) if n < b.memory.meeting), '')
            if previous:
                context['your earlier words'] = previous
        if b.last_kill and b.last_kill >= b.last_resume and 0 <= b.last_tick - b.last_kill <= 90000:
            context['own action'] = {'kill': True}
        if not voting and b.in_progress:
            context['unfinished work'] = b.in_progress
        elif not voting and b.interrupted_walk:
            context['interrupted walk'] = b.interrupted_walk
        if b.last_work and 0 <= b.last_tick-b.last_work[0] <= 65000:
            _, place, kind = b.last_work
            label = kind if kind.endswith(' repair') else kind + ' completed'
            context['last work'] = label + (' near ' + place if place else '')
        if not voting and (v.get('powers') or {}).get('tasks') is True:
            for query in (self.mentioned, self.topic):
                if query and query.question and re.search(
                        r'\b(?:tasks?|jobs?|finish(?:ed)?|complete(?:d)?|wires?|wiring|swipe[ds]?|'
                        r'uploads?|downloads?|fuel|alignment|divert|asteroids?|scan)\b', query.text, re.I):
                    if b.completed_tasks or not b.last_work or b.last_work[2].endswith('repair'):
                        context['my completed tasks'] = b.task_recall(query.text)
                    break
        if self.topic:
            author = names.get(self.topic.speaker, '')
            if self.topic.question:
                context['question'] = b.memory.words(self.topic.text, 120)
                context['asked by'] = author
            elif self.topic.accuses and me in self.topic.names:
                context['challenge'] = author + ': ' + b.memory.words(self.topic.text, 120)
            elif (self.topic.account and own and self.topic.names == (me,) and
                  re.search(r'\bwith\s+' + re.escape(own) + r'\b', self.topic.text, re.I)):
                # A public claim about us may be checked against our own memory.
                context['claimed with me'] = author + ' claims to have been with me at ' + self.topic.room
                context['asked by'] = author
        if self.mentioned and self.mentioned.speaker in alive and names.get(self.mentioned.speaker):
            author = names[self.mentioned.speaker]
            context['question mentioning me'] = author + ': ' + b.memory.words(self.mentioned.text, 120)
        # A second post while we were thinking must not erase the time
        # reference. Each alarm is tied to our own observed starting room.
        queries = [self.topic]
        if not voting and 'question mentioning me' in context and self.mentioned != self.topic:
            queries.append(self.mentioned)
        for query in queries:
            alarm = alarm_name(query.text) if query else ''
            at = b.memory.alarm_places.get(alarm)
            if at and at[1] and 0 <= b.last_tick-at[0] <= 90000:
                context['alarm position'] = f'near {at[1]} at start of {alarm} alarm'
                break
        if self.pressure:
            speaker = names.get(self.pressure.speaker)
            if speaker:
                context['challenge'] = speaker + ': ' + b.memory.words(self.pressure.text, 120)
        intentions = list(dict.fromkeys(names.get(c.speaker, '?') + ': ' + b.memory.words(c.text, 75)
                                        for c in mind.current_claims if STATED.search(c.text)))
        if intentions:
            context['stated intentions only'] = intentions[-2:]
        # Preserve the distinction between a claimed route and an encounter.
        # A match supports one detail. It cannot establish innocence or guilt.
        compared, checks = set(), []
        for claim in reversed(mind.current_claims):
            pid = claim.speaker
            if not claim.account or pid in compared or pid == me:
                continue
            compared.add(pid)
            seen = b.seen.get(pid)
            if (not seen or not mind.same_color(seen) or claim.room in PASSAGES or seen.room in PASSAGES or
                    not 0 <= b.last_tick - seen.tick < 4300):
                continue
            seconds = (b.last_tick - seen.tick) // 1000
            when = f'about {seconds}s' if seconds else 'just'
            relation = 'Same location' if claim.room == seen.room else 'Different locations'
            checks.append(f'{relation}: {names[pid]} said {claim.room}. I saw them near {seen.room} {when} before the meeting')
            if len(checks) == 2:
                break
        if len(checks) < 2:
            # One earlier claim can have scrolled out of the chat window.
            # Recall it only for the topic at hand or a fresh ballot. It
            # carries no score and cannot become a personal sighting.
            if pair := mind.location_pair(m['players'], None if voting else focus):
                checks.append(pair)
        if checks:
            context['alibi checks'] = checks
        # Keep other players' allegations separate from a personal sighting.
        # Exclude repeats, requests for more information and departed players.
        claims = list(dict.fromkeys(names[c.speaker] + ' accused ' + names[c.names[0]]
            for c in mind.current_claims if c.accuses and not c.question and len(c.names) == 1 and not STATED.search(c.text)
            and c.speaker in alive and c.names[0] in alive and c.speaker != c.names[0]
            and names.get(c.speaker) and names.get(c.names[0])))
        if claims:
            context['public accusations (unverified)'] = claims[-3:]
        near, earlier = [], []
        for i, room in b.associations.items():
            if i == me or i not in alive or i not in b.seen or not mind.same_color(b.seen[i]):
                continue
            if i in b.earlier_at_scene:
                place, delay = b.earlier_at_scene[i]
                when = 'under 1s' if delay < 1000 else f'about {round(delay/1000)}s'
                earlier.append((delay, f'{names[i]} near {place} {when} before I saw the body'))
            else:
                near.append(names[i] + ' by ' + room)
        if near:
            context['I saw near a body (not proof)'] = near[:3]
        if b.last_pair:
            victim, other, shade, companion = b.last_pair
            if (other != me and other in alive and other in b.associations and
                    names.get(other) == companion and victim not in alive and
                    other in b.seen and mind.same_color(b.seen[other])):
                context['last sighting'] = (f'I saw {companion} beside {shade}. '
                    f'Under a second later I saw {shade} dead.')
        if earlier and len(near) < 3:
            context['earlier at scene'] = [s for _,s in sorted(earlier)[:min(2,3-len(near))]]
        # Derived from this player's own observations and personal clues only.
        concerns = [(b.suspicions[i] + b.guesses[i] - b.trust[i], name) for i, name in names.items()
                    if name and i != me and i in alive and (i not in b.seen or mind.same_color(b.seen[i]))]
        own_concerns = [name for score, name in sorted(concerns, reverse=True) if score >= 1.]
        if own_concerns:
            context['your suspicions (inferred)'] = own_concerns[:3]
        return context

    @staticmethod
    def ballots(mind, frame, role_vote, wait):
        v, m = frame['view'], frame['view']['meeting']
        # All living, identifiable ballot buttons, including known allies and self.
        # Never break a duplicate-color tie using an internal player number.
        rows = [p for p in m['players'] if not p['dead'] and not p['disconnected'] and mind.names.get(p['id'])]
        labels = [mind.names[p['id']] for p in rows]
        options = [Choice('vote', name, p['id']) for p, name in zip(rows, labels) if labels.count(name) == 1]
        if m['can_skip']:
            options.append(Choice('vote', 'Skip', 253))
        if wait and options:
            options.append(Choice('wait', ''))
        return tuple(options)

    @staticmethod
    def subjects_of(claim, names, me):
        # The object of "Pink, did you see Gray?" is Gray regardless of
        # which seat came first. A single addressee may still be discussed.
        text = claim.text.casefold()
        people = [i for i in claim.names if i not in (me, claim.speaker) and names.get(i)]
        if len(people) > 1 and claim.question:
            addressed = called_color(text)
            people = [i for i in people if names[i] != addressed] or people
        return sorted(people, key=lambda i: text.find(names[i].lower()))

    @staticmethod
    def closing_window(desk, m, heard=0.):
        """Borrow the last typing interval in crowded, slow Quiet vote games.

        The host permits reading the ballot before the silent phase. No
        change to the meeting clock, chat access or legal voting window.
        """
        if not desk.embedded or m.get('ballot_phase') != 1 or not m['can_vote'] or m['own_vote']:
            return False
        size = sum(not p['dead'] and not p['disconnected'] for p in m['players'])
        if size < 8:
            return False
        # Use only anonymous costs. In the first meeting estimate from
        # speech latency until a vote sample is available.
        vote = desk.estimate('baseVote')
        if not desk.times['baseVote'].summary:
            vote = max(vote, desk.estimate('speech') * .8)
        cost = size * vote
        # Quiet vote lasts at most 75 s. In a full room, start thinking
        # a little earlier if the estimated work will overrun that clock.
        # Keep the opening of short meetings free for actual discussion.
        extra = min(6., max(0., cost - 74.)) if heard >= 15. else 0.
        window = min(15., desk.estimate('speech') + 1.8 + extra)
        return cost >= 54. and 1.4 < m['seconds_left'] <= window

    def turn(self, mind, frame, now, deceptive, silent, role_vote, role_message=None):
        v, slot = frame['view'], frame['slot']
        m = v['meeting']
        desk = mind.language.decisions
        stats = desk.stats
        self.choice_source = 'local'
        seconds = m['seconds_left']
        phase = m.get('ballot_phase', 0)
        voting = m['can_vote'] and phase != 1 and not m['own_vote'] and not mind.sent_vote
        # Stagger the request within an open voting window. At the deadline
        # use a verified local fallback only if the model has no valid answer.
        due = max(mind.vote_time - 1.6, self.revote)
        need_vote = voting and (now >= due or seconds < 5.)
        # Only the role's actual limit restricts participation. The host's
        # chosen pace affects timing, never a turn order or a speaker quota.
        talk = (phase != 2 and desk.channel is not None and not silent and m['can_speak'] and seconds > 2.4 and
                'chat' not in v['activity']['details']['awaiting'])
        if self.pressure and (now - self.pressure_at > 32. or self.pressure not in mind.current_claims[-5:]):
            stats['challenges_passed'] += 1
            self.pressure = None
        if self.mentioned and (now - self.mentioned_at > 32. or self.mentioned not in mind.current_claims[-5:]):
            self.mentioned = None
        version = mind.book.last_line
        q = desk.jobs.get(slot)
        # A draft belongs to the exact meeting, recipient and transcript.
        # Never promote it until the host grants a real ballot. While the
        # clock changes phases a view can briefly have no legal buttons.
        if q and q.preparing:
            valid = q.version == version and not m['own_vote'] and not mind.sent_vote
            if valid and phase == 1 and q.deadline > now:
                if seconds <= 1.2:
                    return
                valid = (m['can_vote'] and q.audience == Audience.current(frame) and
                         set(q.options) == set(self.ballots(mind, frame, role_vote, False)))
                if valid:
                    return
            if (valid and phase == 2 and voting and q.audience == Audience.current(frame, ballot=True) and
                    set(q.options) == set(self.ballots(mind, frame, role_vote, False)) and
                    q.deadline > now and (q.ticket is not None or q.selected is not None)):
                fresh = self.context(mind, frame, deceptive, role_vote, voting=True)
                fresh['remaining'] = q.context.get('remaining')
                if fresh == q.context:
                    # The vote is now authorized. Only its delivery grace
                    # starts here. The original deadline still bounds it.
                    if q.ready:
                        q.ready = now
                    q.preparing = False
                    q.earliest = max(due, now)
                    q.deadline = min(q.deadline, now + seconds - 1.25)
                    stats['considered'] += 1
            if q.preparing:
                desk.cancel(slot)
                stats['draft_retired'] += 1
                q = None
        # Keep any speaker already generating a thought. Everyone else
        # can consider a vote privately during the final typing interval.
        heard = now - mind.speaking_since if mind.speaking_since is not None else 0.
        if (not mind.sent_vote and not role_message and self.closing_window(desk, m, heard)
                and not (q and (q.ticket is not None or q.selected is not None))
                and not (talk and seconds > 3. and (self.pressure or self.mentioned)
                         and self.previous != version)):
            audience = Audience.current(frame)
            if audience:
                options = list(self.ballots(mind, frame, role_vote, False))
                mind.rng.shuffle(options)
                if options:
                    desk.cancel(slot)
                    if desk.offer(Question(audience, True, version, tuple(options),
                                  self.context(mind, frame, deceptive, role_vote, voting=True), 1., now,
                                  now + seconds + 10., quiet_vote=True, preparing=True)):
                        return
                    q = None
        # New testimony can merit a response before an uncast vote. Give a
        # fresh reply in flight room to finish. Never delay a submitted vote.
        defend = 10. + 1.8 * len(m['players'])
        finish = max(12., 2. + 1.5*len(m['players']))
        if desk.embedded:
            finish = 2.6 + desk.estimate('baseVote')
            defend = finish + desk.estimate('speech')
        if (talk and (self.pressure and now - self.pressure_at < 8. or
                      self.mentioned and now - self.mentioned_at < 8.) and
                seconds > defend and not (q and q.ballot and (q.ticket or q.selected is not None))):
            need_vote = False
        if (self.role_tried or m['own_vote'] or mind.sent_vote or seconds <= 6. or
                role_message and not mind.names.get(role_message.target)):
            role_message = None
        if q and q.role_message and q.role_message != role_message:
            desk.cancel(slot)
            stats['invalidated'] += 1
            q = None
        # Finish a fresh answer already being written if there is plenty
        # of time for this player's ballot. Its grant is still rechecked.
        if (talk and q and not q.ballot and (q.ticket or q.selected is not None)
                and seconds > finish):
            need_vote = False
        if q and (q.audience != Audience.current(frame, ballot=q.ballot) or
                  q.ballot and not need_vote and not q.ticket and q.selected is None or
                  q.ballot and not voting or not q.ballot and (not talk or need_vote)):
            desk.cancel(slot)
            stats['invalidated'] += 1
            q = None
        if q and q.version != version:
            # A new statement can change a ballot or make a reply obsolete.
            # Never hold a vote past its deadline for repeated late interruptions.
            new = mind.current_claims[-1] if mind.current_claims else None
            affects_vote = new and (new.accuses or new.account or STATED.search(new.text) or
                                    new.names and not new.question)
            running = q.ticket is not None or q.selected is not None
            revise = q.ballot and (not running or self.revisions < 2 and affects_vote and seconds > 5.)
            if revise or not q.ballot:
                desk.cancel(slot)
                if revise and running:
                    self.revisions += 1
                    stats['reconsidered'] += 1
                elif running:
                    stats['refreshed'] += 1
                q = None
        if q and q.selected is not None:
            if now < q.earliest:
                return
            if q.ballot:
                chosen = q.options[q.selected]
                desk.cancel(slot)
                if chosen.intent == 'wait' and seconds > 3.5:
                    self.waited = True
                    self.revote = now + min(seconds-3., mind.rng.uniform(2.2, 4.4))
                    stats['deferred'] += 1
                    return
                if chosen in self.ballots(mind, frame, role_vote, False):
                    stats['votes'] += 1
                    stats[q.vote_tier + '_votes'] += 1
                    self.choice_source = q.source
                    return chosen
                stats['invalidated'] += 1
                q = None
            elif q.role_message:
                # The role request is distinct from a public chat turn.
                # Reuse neither its output nor its address for a public line.
                if v['activity']['details']['chat_at'] > v['tick']:
                    return
                desk.cancel(slot)
                self.role_tried = True
                if not q.selected:
                    stats['listened'] += 1
                    return
                self.choice_source = q.source
                self.next_turn = now + 3.5
                stats[q.source + '_ability'] += 1
                stats['ability_lines'] += 1
                return Choice(q.role_message.kind, q.selected, q.role_message.target)
            elif not q.selected:
                desk.cancel(slot)
                if q.context.get('challenge'):
                    stats['challenge_screened' if q.screened else 'challenge_listened'] += 1
                    self.pressure = None
                if q.context.get('question mentioning me'):
                    stats['mention_screened' if q.screened else 'mention_listened'] += 1
                    self.mentioned = None
                mind.next_plan = q.next_plan
                self.previous = q.version
                self.next_turn = now + mind.rng.uniform(1.25, 2.6)
                self.listen_until = 0. if self.revisited else now + mind.rng.uniform(4.8, 7.6)
                self.topic = None
                stats['listened'] += 1
                return
            elif (now >= max(mind.language.next_message, self.react_after, mind.talk_after) and
                    v['activity']['details']['chat_at'] <= v['tick']):
                desk.cancel(slot)
                line = q.selected
                if (plain(line) in {plain(c.text) for c in mind.current_claims} or
                        plain(line) in {plain(s) for s in mind.said} or
                        mind._wording(line) in mind.recent_wording):
                    stats['invalidated'] += 1
                    self.previous = q.version
                    self.next_turn = now + 1.5
                    return
                # Classify after generation for anonymous counts. This is
                # never a menu of messages, prompts or permitted opinions.
                topic = ('answer' if self.topic and self.topic.question else
                         'report' if me_report(q.context, line) else
                         'explain' if re.search(r'\b(?:since|because|so|vote|skip|sus|trust|think)\b', line, re.I) else
                         'ask' if '?' in line else
                         'interject' if mind.current_claims and any(
                             name and name.lower() in plain(line).split() for name in mind.names.values()) else 'account')
                chosen = Choice(topic, line)
                if q.context.get('challenge'):
                    stats['challenge_spoken'] += 1
                    self.pressure = None
                if q.context.get('question mentioning me'):
                    stats['mention_spoken'] += 1
                    self.mentioned = None
                mind.next_plan = q.next_plan
                self.previous = q.version
                self.listen_until = 0.
                self.reacted.add(chosen.intent)
                self.topic = None
                self.next_turn = now + mind.rng.uniform(3.9, 6.6)
                mind.language.next_message = now + PACING[mind.language.pace]
                self.choice_source = q.source
                stats[q.source + '_spoken'] += 1
                stats['spoken'] += 1
                if chosen.intent == 'interject':
                    stats['public_reactions'] += 1
                return chosen
        if voting and seconds <= 2.0:
            desk.cancel(slot)
            fallback = role_vote or mind._vote(frame, deceptive)
            if fallback:
                stats['vote_fallback'] += 1
                self.choice_source = 'deadline'
                return Choice('vote', '', fallback.target)
            return
        if q and (q.ticket is not None or q.selected is not None or q.version == version):
            return
        if need_vote:
            size = len(m['players'])
            # Reconsidering costs another generation. Only offer that when
            # there is still discussion to listen to and enough time left.
            cost = 1.3*desk.estimate('baseVote') if desk.embedded else 1.12
            allow_wait = phase != 2 and not self.waited and seconds > max(8., 3.+cost*size)
            options = list(self.ballots(mind, frame, role_vote, allow_wait))
            mind.rng.shuffle(options)
            audience = Audience.current(frame, ballot=True)
            if options and audience:
                # New testimony refreshes the evidence for a pending vote.
                # Do not re-order the entire queue by the host's seat loop.
                desk.offer(Question(audience, True, version, tuple(options),
                           self.context(mind, frame, deceptive, role_vote, voting=True), 1, min(now, due),
                           now + seconds - 1.25, quiet_vote=phase == 2))
            return
        if self.listen_until and now > self.listen_until and self.idle_rechecks < 1:
            # The room went quiet after we chose to listen. Reconsider once,
            # with the new remaining time. Silence stays a valid choice.
            self.previous = -1
            self.idle_rechecks += 1
            self.listen_until = 0.
        if (not talk or now < self.next_turn or now < self.react_after or
                now + max(.8, desk.speech_lead) < mind.language.next_message):
            return
        # After a lull each listener may take another look at the same
        # conversation once. An actual new claim opens a new discussion.
        # Don't retry indefinitely if the model declines, or fill the
        # voting window with late requests.
        reconsider = self.previous == version
        if reconsider:
            if (not desk.embedded or mind.language.pace != 'lively' or self.revisited or
                    not mind.current_claims or role_message or mind.sent_vote or m['own_vote'] or
                    seconds <= max(10., desk.estimate('speech') + 3.) or
                    voting and due-now <= desk.estimate('speech') + 2.):
                return
            if self.revisit_at is None:
                self.revisit_at = now + mind.rng.uniform(12., 19.)
            if now < self.revisit_at:
                return
        audience = Audience.current(frame)
        if not audience:
            return
        earliest = max(self.next_turn, mind.talk_after, self.react_after)
        context = self.context(mind, frame, deceptive, role_vote)
        if role_message:
            context.update(channel=role_message.kind, subject=mind.names[role_message.target])
        elif mind.planning:
            context['planning'] = True
            context['your earlier plan'] = mind.earlier_plan
        if reconsider:
            context['conversation paused'] = True
        offered = desk.offer(Question(audience, False, version, (), context, self.interest(mind,context),
                                      earliest, now + seconds - 1.8, role_message=role_message))
        if offered and reconsider:
            self.revisited = True
            stats['lull_considered'] += 1
