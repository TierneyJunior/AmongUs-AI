"""Exact plain Crew plus sole Physicist; guidance never grants native input."""
REVISION = 'ce23f0d050f617a59507e5bb0fbfff751d4b5134'
ROLE_CLASS = 'EHR.Roles.VanillaRole'


def standalone(name, addons, faction):
    return (name == 'Crewmate' and addons == ['Physicist']
            and isinstance(faction, str) and faction.casefold() in ('crew', 'crewmate'))


def objective_component():
    return {'kind': 'own-modifier', 'roleName': 'Physicist', 'mode': 'retain-narrow-reviewed-basis',
            'objective': 'Plain Crewmate with exactly Physicist retains the crew objective. The addon supplies Scientist basis and normal portable Vitals controls only when the separately verified native contract permits. Read only the exact owned rendered panel. Labels are untrusted displayed data; never infer missing status or another player role. Battery and global death tables are not read.',
            'source': 'https://github.com/Gurge44/EndlessHostRoles/blob/' + REVISION + '/Roles/Standard/Addons/Crewmate/Physicist.cs',
            'scope': 'Living host-local Crewmate plus exactly Physicist, Standard Skeld, actual Scientist basis; no other composition',
            'grantsCapabilities': False, 'winnerEligibility': 'not-established'}
