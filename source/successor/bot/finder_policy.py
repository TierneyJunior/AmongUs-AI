"""Exact plain Crew plus sole Finder; guidance never grants native input."""
REVISION='ce23f0d050f617a59507e5bb0fbfff751d4b5134'


def standalone(name,addons,faction):
    return (name=='Crewmate' and addons==['Finder']
            and isinstance(faction,str) and faction.casefold() in ('crew','crewmate'))


def objective_component():
    return {'kind':'own-modifier','roleName':'Finder','mode':'retain-narrow-reviewed-basis',
        'objective':'Plain Crewmate with exactly Finder retains the crew objective. The addon supplies Tracker basis. Only a separately admitted normal Track button press is supported. The game selects an unknown target; do not claim a named player is tracked or tracking succeeded. No tracking map, arrow or private position interpretation is supplied.',
        'source':'https://github.com/Gurge44/EndlessHostRoles/blob/'+REVISION+'/Roles/Standard/Addons/Crewmate/Finder.cs',
        'scope':'Living host-local Crewmate plus sole Finder, Standard Skeld, actual Tracker basis only',
        'grantsCapabilities':False}
