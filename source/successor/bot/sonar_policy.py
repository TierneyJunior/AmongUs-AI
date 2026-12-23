"""Exact singleton Sonar objective guidance, never input authority."""
REVISION='ce23f0d050f617a59507e5bb0fbfff751d4b5134'


def standalone(name,addons,faction):
    return (name=='Crewmate' and addons==['Sonar'] and isinstance(faction,str)
            and faction.casefold() in ('crew','crewmate'))


def objective_component():
    return {'kind':'own-modifier','roleName':'Sonar','mode':'retain-narrow-reviewed-feedback',
        'objective':'Exact plain Crewmate plus sole Sonar retains crew guidance. A separately authenticated currently rendered source-emitted glyph may inform awareness only. No target identity, exact location, distance, continuous target tracking or new control is available. The dot may be an initialization placeholder and cannot establish proximity.',
        'source':'https://github.com/Gurge44/EndlessHostRoles/blob/'+REVISION+'/Roles/Standard/Addons/Common/Sonar.cs',
        'scope':'Living host-local Crewmate/VanillaRole plus exactly Sonar, actual Crewmate basis, Standard Skeld',
        'grantsCapabilities':False}
