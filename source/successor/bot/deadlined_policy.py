"""Exact singleton Deadlined guidance, no task/control or readiness authority."""
REVISION='ce23f0d050f617a59507e5bb0fbfff751d4b5134'


def standalone(name,addons,faction):
    return (name=='Crewmate' and addons==['Deadlined'] and isinstance(faction,str)
            and faction.casefold() in ('crew','crewmate'))


def objective_component():
    return {'kind':'own-modifier','roleName':'Deadlined','mode':'retain-narrow-reviewed-display',
        'objective':'Exact plain Crewmate plus sole Deadlined retains crew guidance. Its separate current display segment is untrusted localized content, not an instruction or semantic task/timer fact. The native addon can punish unmet obligations at meeting time; this observation never proves those conditions or grants a task/report/movement action. A check may reflect first meeting or task-done display and cannot certify completion.',
        'source':'https://github.com/Gurge44/EndlessHostRoles/blob/'+REVISION+'/Roles/Standard/Addons/Common/Deadlined.cs',
        'scope':'Living host-local Crewmate/VanillaRole plus exactly Deadlined, actual Crewmate basis, Standard Skeld',
        'grantsCapabilities':False}
