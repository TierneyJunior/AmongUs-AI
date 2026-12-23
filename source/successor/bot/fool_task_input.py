"""Fool-only selected ordinary-task fence. Not a repair or installation grant."""
import registered_crew_task_compatibility as compatibility
from session_io import SkillCancelled

# Deliberately explicit, never populated from a solver or role registry.
ORDINARY_TYPES = frozenset(('FixWiring', 'UploadData', 'InspectSample', 'SubmitScan',
                           'PrimeShields', 'StartReactor', 'CalibrateDistributor'))


def _exact_fool(state):
    role = state.get('role') if isinstance(state, dict) else None
    return (isinstance(role, dict) and role.get('roleName') == 'Crewmate'
            and role.get('subRoles') == ['Fool'])


def _ordinary(task):
    return (isinstance(task, dict) and type(task.get('index')) is int and task['index'] >= 0
            and type(task.get('instanceId')) is int and type(task.get('taskType')) is str
            and task['taskType'] in ORDINARY_TYPES and task.get('complete') is False)


def candidate_allowed(state, task):
    # This is an additional restriction, never standalone action admission.
    if not _exact_fool(state):
        return True
    return compatibility.observation(state) is not None and _ordinary(task)


def require_selection(initial, current, task_index, *, prepared=None):
    states = (initial, current) if prepared is None else (initial, prepared, current)
    if not any(_exact_fool(state) for state in states):
        return  # Positively outside this new scope still uses all inherited gates.
    if type(task_index) is not int or task_index < 0 or not all(_exact_fool(state) for state in states):
        raise SkillCancelled('Fool ordinary task scope or selected index changed')
    tokens = [compatibility.lifecycle_token(state) for state in states]
    if any(token is None for token in tokens) or len(set(tokens)) != 1:
        raise SkillCancelled('Fool original compatibility receipt changed')
    # Historical initial/prepared identities are not refreshed into new permission.
    if compatibility.observation(current) is None:
        raise SkillCancelled('Fool current compatibility receipt unavailable')
    identities = []
    for state in states:
        tasks = state.get('tasks')
        items = tasks.get('items') if isinstance(tasks, dict) else None
        if not isinstance(items, list):
            raise SkillCancelled('Fool selected task assignment unavailable')
        selected = [task for task in items if isinstance(task, dict)
                    and type(task.get('index')) is int and task['index'] == task_index]
        if len(selected) != 1 or not _ordinary(selected[0]):
            raise SkillCancelled('Fool selected task is not an allowed ordinary task')
        task = selected[0]
        identities.append((task['index'], task['instanceId'], task['taskType']))
    if len(set(identities)) != 1:
        raise SkillCancelled('Fool selected ordinary task identity changed')


def require_command(initial, current, task_index, command, *, prepared=None):
    require_selection(initial, current, task_index, prepared=prepared)
    states = (initial, current) if prepared is None else (initial, prepared, current)
    if not any(_exact_fool(state) for state in states):
        return
    if (not isinstance(command, dict) or type(command.get('taskIndex')) is not int
            or command['taskIndex'] != task_index):
        raise SkillCancelled('Fool command does not select this runtime task')
