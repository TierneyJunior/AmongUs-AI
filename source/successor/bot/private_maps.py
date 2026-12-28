"""Public room geometry for one match. No global 'current map' shared by guests."""
from __future__ import annotations

from math import hypot, atan2, pi
import re

MAPS = ('The Skeld', 'MIRA HQ', 'Polus', 'Dleks', 'The Airship', 'The Fungle')
MODES = ('', 'Standard', 'Solo PVP', 'Free For All', 'Stop and Go', 'Hot Potato', 'Hide and Seek',
         'Speedrun', 'Capture the Flag', 'Natural Disasters', 'Room Rush', 'King of the Zones', 'Quiz',
         'The Mind Game', 'Bed Wars', 'Deathrace', 'Mingle', 'Snowdown', 'Doom Tag')


def lobby_ship(number):
    return MAPS[number] if number in range(len(MAPS)) else 'a custom map'


NAMES = {
    'UpperEngine': 'Upper Engine', 'LowerEngine': 'Lower Engine', 'LifeSupp': 'O2',
    'Nav': 'Navigation', 'Comms': 'Communications', 'MedBay': 'MedBay', 'Specimens': 'Specimen Room',
    'Launchpad': 'Launchpad', 'GapRoom': 'Gap Room', 'HallOfPortraits': 'Portraits',
    'ViewingDeck': 'Viewing Deck', 'Decontamination2': 'Decontamination 2',
    'Decontamination3': 'Decontamination 3', 'MeetingRoom': 'Meeting Room',
    'Cockpit': 'Cockpit', 'VaultRoom': 'Vault', 'CargoBay': 'Cargo Bay',
}


def dynamic(view):
    field = (view or {}).get('field')
    return field if field and not field['skeld'] else None


def ship(field):
    provider = field.get('provider', '')
    if provider in ('Submerged', 'LevelImposter', 'Custom'):
        return 'custom ship' if provider == 'Custom' else provider
    number = field['map']
    if 0 <= number < len(MAPS) and (number or field['skeld']):
        return MAPS[number]
    return 'custom ship'


def label(point):
    value = point['name']
    return NAMES.get(value, re.sub(r'(?<=[a-z])(?=[A-Z0-9])', ' ', value).replace('_', ' '))


def at_station(field, station):
    if field:
        candidates = [p for p in field['places'] if p['room'] == station['room'] and p['id'] < 110]
        if len(candidates) > 1 and 'x' in station and 'y' in station:
            return min(candidates, key=lambda p: hypot(p['x'] - station['x'], p['y'] - station['y']))
        if len(candidates) == 1:
            return candidates[0]


def current_room(view):
    field = dynamic(view)
    if field:
        area = view.get('area')
        # Open corridors can fall outside room colliders. The observer still
        # knows their own deck, even when there is no room in the HUD.
        if (area in ('Hallway', '0') and field.get('provider') == 'Submerged' and
                field.get('map') == 6 and 'y' in view):
            return 'Upper Hallway' if view['y'] > -6.19 else 'Lower Hallway'
        for p in field['places']:
            if area == p['name'] or area == str(p['room']):
                return label(p)
        return 'the hall'


def map_points(field):
    return tuple((p['id'], p['room'], label(p)) for p in field['places'])


def travel_distance(view, target):
    """Rank destinations. Interaction ranges still use real world coordinates."""
    field = view.get('field') or {}
    dx, dy = target['x'] - view['x'], target['y'] - view['y']
    if (field.get('provider') == 'Submerged' and field.get('map') == 6 and
            (view['y'] > -6.19) != (target['y'] > -6.19)):
        # Two decks are rendered with the same footprint. A living player
        # budgets an elevator approach and ride. A ghost can change directly.
        dy -= 48.119 if target['y'] > -6.19 else -48.119
        return hypot(dx, dy) + (2. if view.get('dead') else 18.)
    return hypot(dx, dy)


def ordered_places(field, origin, recent, bias, *, preferred=None, direction=-1, avoid=(), restricted=0,
                   heading=None):
    """Use the player's bearing, memories and visible danger, never hidden destinations."""
    options = []
    x, y = origin
    for point in field['places']:
        if restricted and point['room'] == restricted:
            continue
        dx, dy = point['x'] - x, point['y'] - y
        dist = hypot(dx, dy)
        if dist <= point['radius'] + .25:
            continue
        # A stable preference for our side of this particular layout.
        travel = travel_distance({'x': x, 'y': y, 'field': field}, point)
        score = .27 * travel + 5 * recent.count(point['id'])
        score -= (dx * bias[0] + dy * bias[1]) / dist
        if heading:
            score -= 1.8 * (dx * heading[0] + dy * heading[1]) / dist
        if preferred is not None and preferred == point['room']:
            score -= 40
        if direction in range(8):
            sector = round(atan2(dy, dx) * 4 / pi) % 8
            score += 4 * min((sector - direction) % 8, (direction - sector) % 8)
        if avoid:
            # Prefer a first step away from danger to a distant room behind it.
            score -= 3.6 * min(hypot(x + dx/dist - q['x'], y + dy/dist - q['y']) for q in avoid)
            score -= .22 * min(hypot(point['x'] - q['x'], point['y'] - q['y']) for q in avoid)
        options.append((score, point))
    return sorted(options, key=lambda choice: choice[0])
