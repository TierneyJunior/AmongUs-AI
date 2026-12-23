"""One meeting participant. Free public speech and private intentions, with a live ballot."""
from __future__ import annotations

import re
from private_decisions import Choice, Question
from private_language import Audience, PACING
from private_memory import alarm_name, subjects
from private_voice import mission, plain
from private_destinations import PASSAGES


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
        self.revisions = 0
        self.previous = -1
        self.choice_source = 'local'
        self.react_after = 0.
        self.role_tried = False

    def hear(self, claim, now, *, me=None):
        self.idle_rechecks = 0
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
        elif context.get('question mentioning me'):
            weight += 15.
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

    def context(self, mind, frame, deceptive, role_vote, *, voting=False):
        b = mind.book
        v, m = frame['view'], frame['view']['meeting']
        me = v['player']
        names = mind.names
        prompts = ([self.topic] if self.topic else []) + list(reversed(mind.current_claims[-2:]))
        focus = [names[i] for c in prompts
                 for i in (*self.subjects_of(c, names, me), c.speaker) if names.get(i) and i != me]
        interests = mind.current_claims[-2:]
        if self.topic and self.topic not in interests:
            interests.append(self.topic)
        if self.mentioned and self.mentioned not in interests:
            interests.append(self.mentioned)
        context = b.memory.context(b.last_tick, focus, *subjects(interests))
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
        # All public posts, regardless of who wrote them, are claims.
        # Exclude our own posts from other witnesses' evidence for voting.
        for field in ('public chat', 'earlier meeting'):
            context[field] = [line for line in context.get(field, ()) if not line.startswith(own + ': ')]
        if b.stories and not voting:
            context['you said'] = [line for n,line in b.stories if n == b.memory.meeting][-2:]
            previous = next((line for n,line in reversed(b.stories) if n < b.memory.meeting), '')
            if previous:
                context['your earlier words'] = previous
        if b.last_kill and b.last_kill >= b.last_resume and 0 <= b.last_tick - b.last_kill <= 90000:
            context['own action'] = {'kill': True}
        if b.last_work and 0 <= b.last_tick-b.last_work[0] <= 65000:
            _, place, kind = b.last_work
            context['last work'] = kind + ' completed' + (' near ' + place if place else '')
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
            alarm = alarm_name(self.topic.text)
            at = b.memory.alarm_places.get(alarm)
            if at and 0 <= b.last_tick-at[0] <= 90000:
                context['alarm position'] = f'near {at[1]} at start of {alarm} alarm'
        if self.mentioned and self.mentioned.speaker in alive and names.get(self.mentioned.speaker):
            author = names[self.mentioned.speaker]
            context['question mentioning me'] = author + ': ' + b.memory.words(self.mentioned.text, 120)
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
        near = [names[i] + ' by ' + room for i, room in b.associations.items()
                if i != me and i in alive and i in b.seen and mind.same_color(b.seen[i])]
        if near:
            context['I saw near a body (not proof)'] = near[:3]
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
            people = [i for i in people if not text.startswith(names[i].lower() + ',')] or people
        return sorted(people, key=lambda i: text.find(names[i].lower()))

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
        if (talk and (self.pressure and now - self.pressure_at < 8. or
                      self.mentioned and now - self.mentioned_at < 8.) and
                seconds > 10. + 1.8 * len(m['players']) and not (q and q.ballot)):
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
                and seconds > max(12., 2. + 1.5*len(m['players']))):
            need_vote = False
        if q and (q.audience != Audience.current(frame, ballot=q.ballot) or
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
                self.listen_until = now + mind.rng.uniform(4.8, 7.6)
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
            allow_wait = not self.waited and seconds > max(8., 3.+1.12*size)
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
        if (not talk or now < self.next_turn or self.previous == version or
                now < self.react_after or now + max(.8, desk.speech_lead) < mind.language.next_message):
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
        desk.offer(Question(audience, False, version, (), context, self.interest(mind,context), earliest,
                            now + seconds - 1.8,
                            role_message=role_message))
