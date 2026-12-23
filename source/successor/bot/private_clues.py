"""Local interpretations of the current guest's own displayed evidence."""
from collections import Counter
from functools import lru_cache

from private_classic import ROLES
from private_social import ROOMS, color

FORENSIC_DARK = frozenset((0, 1, 2, 6, 8, 9, 12, 15))
ENIGMA_DARK = frozenset((1, 2, 6, 8, 9, 12, 15, 16))
TITLES = {name.removesuffix('EHR').lower(): profile for name, profile in ROLES.items()}
LETTERS = {name: Counter(name.upper()) for name in TITLES}


@lru_cache(maxsize=128)
def likely_teams(letters):
    """A shuffled letter only narrows the possibilities. Never read assignments."""
    if len(letters) < 3 or not letters.isascii() or not letters.isalpha():
        return frozenset()
    clue = Counter(letters.upper())
    return frozenset(TITLES[k].faction for k, options in LETTERS.items() if options >= clue)


class ClueBook:
    """Discard at the next discussion. Only derived confidence can persist."""
    def __init__(self):
        self.processed = set()
        self.notes = []
        self.roles = set()
        self.last_contact = self.person = -1

    def remember(self, council, player):
        if player.v['dead'] or not player.v['meeting']:
            return
        rows = {p['id']: p['color'] for p in player.v['meeting']['players'] if p['id'] in council.eligible}
        evidence = player.book
        cues = player.cues
        role = player.role
        def note(text):
            if text not in self.notes and len(self.notes) < 3:
                self.notes.append(text)
        # Name colours and printed reasons offer alternative explanations.
        # They never identify a killer and do not contain another player's vote.
        for i in council.fallen:
            badge = player.signs.get(i, {}).get('badge')
            key = (i, badge)
            if not badge or key in self.processed:
                continue
            self.processed.add(key)
            if badge in ('delayed-end', 'other-end'):
                note('death may be indirect')
                for j in rows:
                    if j in evidence.associations:
                        evidence.guesses[j] *= .65
            elif badge == 'fallen-hostile':
                note('possible attacker dead')
            elif badge == 'fallen-crew':
                note('possible crewmate dead')
            elif badge == 'fallen-neutral':
                note('a separate team may be involved')
        for token in sorted(cues - self.processed):
            if role == 'Mortician' and token.startswith('last-contact-'):
                i = int(token.rsplit('-', 1)[1])
                if i in rows and color(rows[i]):
                    self.last_contact = i
                    evidence.guesses[i] += 1.1
                    note('last contact clue: ' + color(rows[i]))
            elif role == 'Captain' and token.startswith('itinerary-'):
                _, room, target = token.split('-')
                i = int(target)
                if i in rows and int(room) in range(1, len(ROOMS)):
                    location = ROOMS[int(room)]
                    note(f'itinerary clue: {color(rows[i])} by {location}')
            elif role == 'Insight' and token.startswith('in-play-'):
                if token[8:] in TITLES:
                    self.roles.add(token[8:])
                    if TITLES[token[8:]].faction in ('impostor', 'coven'):
                        note('indication of another threat')
            elif role == 'Enigma' and token.startswith('enigma-color-'):
                clue = int(token[13:])
                matches = [i for i, tone in rows.items() if tone == clue]
                if len(matches) == 1:
                    self.person = matches[0]
                    evidence.guesses[self.person] += 3.4
                    note('possible color: ' + color(clue))
            elif (role, token.rsplit('-', 1)[0]) in (('Forensic', 'forensic'), ('Enigma', 'enigma')) and (
                    token.endswith('-dark') or token.endswith('-light')):
                dark = FORENSIC_DARK if role == 'Forensic' else ENIGMA_DARK
                matches = [i for i, tone in rows.items() if tone >= 0 and (tone in dark) == token.endswith('-dark')]
                for i in matches:
                    evidence.guesses[i] += .55 if len(matches) > 1 else 1.6
                if matches:
                    note('possible color group: ' + token.rsplit('-', 1)[-1])
            elif role == 'Forensic' and token == 'old-remains':
                for i in evidence.associations:
                    evidence.guesses[i] *= .4
                note('older body, people nearby may have arrived later')
            elif role == 'Forensic' and token == 'likely-suicide':
                for i in evidence.associations:
                    evidence.guesses[i] *= .2
                note('possible self-inflicted death')
            elif role == 'Enigma' and token in ('killer-dead', 'enigma-crew'):
                note('possible ability misfire')
            elif role == 'Enigma' and token == 'enigma-hostile':
                note('likely attack')
            elif role == 'MeetingManager' and token == 'vote-swap':
                note('vote swapping possible')
            elif role == 'MeetingManager' and token in ('bad-guess', 'inspection'):
                note('meeting ability detected')
            elif role == 'Medium' and token in ('affirmed', 'denied'):
                note('medium reply: ' + token)
            else:
                continue
            self.processed.add(token)
        checked = council.review
        if checked and checked.target in council.alive and checked not in council.reviewed:
            who = checked.target
            if role == 'FortuneTeller':
                exact = next((t[11:] for t in cues if t.startswith('divination-') and t[11:] in TITLES), None)
                if exact:
                    profile = TITLES[exact]
                    council.identified[who] = profile.name.removesuffix('EHR')
                    if profile.faction in ('impostor', 'coven'):
                        evidence.suspicions[who] = max(3.8, evidence.suspicions[who])
                    elif profile.faction == 'crew':
                        evidence.trust[who] += 1.5
                    council.reviewed.add(checked)
            if role == 'Clerk' and 'work-recorded' in cues:
                evidence.trust[who] += .45
                council.reviewed.add(checked)
            if role == 'Inquisitor' and 'knows-others' in cues:
                note('possible witness: ' + council.contacts[who])
                council.reviewed.add(checked)
            if role == 'Inquirer' and cues & {'role-match', 'role-mismatch'}:
                # The host may configure false results. Neither verdict is proof.
                if 'role-mismatch' in cues:
                    evidence.suspicions[who] += .9
                else:
                    evidence.trust[who] += .55
                council.reviewed.add(checked)
