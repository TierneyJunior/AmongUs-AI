"""Exact plain-crew/sole-Nimble scope, separate from generic addon retention.

Static own-objective guidance never supplies native permission or winner proof.
The Engineer adapter additionally checks actual owned basis, source and options.
"""
from __future__ import annotations

REVISION = 'ce23f0d050f617a59507e5bb0fbfff751d4b5134'
SOURCE = f'https://github.com/Gurge44/EndlessHostRoles/blob/{REVISION}/'
ROUTE = 'native-nimble-engineer-input-only'
VERSION = 1
ROLE_CLASS = 'EHR.Roles.VanillaRole'
ROLES = frozenset({'Crewmate', 'CrewmateEHR'})


def standalone(name, addons, faction):
    return (isinstance(name, str) and name in ROLES and addons == ['Nimble']
            and isinstance(faction, str) and faction.casefold() in ('crew', 'crewmate'))


def owner_identity(state):
    if not isinstance(state, dict): return None
    role, player, game = (state.get(field) for field in ('role', 'self', 'game'))
    if not all(isinstance(value, dict) for value in (role, player, game)): return None
    if (role.get('available') is not True or player.get('alive') is not True
            or game.get('started') is not True or game.get('meeting') is not False
            or not standalone(role.get('roleName'), role.get('subRoles'), role.get('faction'))
            or role.get('roleClass') != ROLE_CLASS or type(player.get('id')) is not int
            or not 0 <= player['id'] <= 255 or type(role.get('localPlayerId')) is not int
            or role['localPlayerId'] != player['id']
            or not all(isinstance(role.get(field), str) and 0 < len(role[field]) <= 128
                       for field in ('executionContextToken', 'roundContextToken'))): return None
    return (player['id'], role['roleName'], role['roleClass'], role['faction'],
            tuple(role['subRoles']), role['executionContextToken'], role['roundContextToken'])


def objective_component():
    return {'kind': 'own-modifier', 'roleName': 'Nimble', 'mode': 'retain-narrow-reviewed-basis',
            'objective': 'Exact plain Crewmate with sole Nimble retains crew objective guidance. '
                         'The addon changes the native basis to Engineer; actual own basis and input '
                         'availability must pass the separate native contract.',
            'source': SOURCE + 'Roles/Standard/Addons/Crewmate/Nimble.cs#L1-L23',
            'implementationGitBlob': 'd8e4b8678b894ff225fbc6b8ed7aac39777c78e1',
            'basisSource': SOURCE + 'Modules/ExtendedPlayerControl.cs#L2348-L2359',
            'scope': 'Crewmate or CrewmateEHR plus exactly Nimble; no other role or addon combination',
            'grantsCapabilities': False, 'winnerEligibility': 'not-established'}
