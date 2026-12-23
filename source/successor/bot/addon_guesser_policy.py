"""Only plain Crewmate plus exactly Guesser; no generic addon permission."""
REVISION = 'ce23f0d050f617a59507e5bb0fbfff751d4b5134'
ROLE_CLASS = 'EHR.Roles.VanillaRole'

def standalone(name, addons, faction):
    return name == 'Crewmate' and addons == ['Guesser'] and isinstance(faction, str) and faction.casefold() in ('crew', 'crewmate')

def objective_component():
    return {'kind': 'own-modifier', 'roleName': 'Guesser', 'mode': 'retain-narrow-reviewed-chooser',
            'objective': 'Plain Crewmate with exactly Guesser retains the crew objective. A guessed role is a hypothesis, not observed truth. A wrong guess can kill you; correct guesses may kill another player. Native restrictions and remaining uses may refuse any request. Prefer abstaining without public evidence.',
            'source': 'https://github.com/Gurge44/EndlessHostRoles/blob/' + REVISION + '/Roles/Standard/Addons/Common/Guesser.cs',
            'scope': 'Crewmate plus exactly Guesser only; no other composition',
            'grantsCapabilities': False, 'winnerEligibility': 'not-established'}
