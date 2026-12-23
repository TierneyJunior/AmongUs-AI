"""Exact same-instance task receipts; malformed or regressed state is not progress."""


def normal_task_assignment(state):
    """Validate the whole list, including skipped and completed tasks."""
    tasks = state.get('tasks') if isinstance(state, dict) else None
    items = tasks.get('items') if isinstance(tasks, dict) else None
    if not isinstance(items, list):
        raise RuntimeError('normal task input assignment is unavailable')
    identities, indexes, instances = [], set(), set()
    for task in items:
        if (not isinstance(task, dict) or type(task.get('index')) is not int or task['index'] < 0
                or type(task.get('instanceId')) is not int or not isinstance(task.get('taskType'), str)
                or not task['taskType'].strip() or task['index'] in indexes or task['instanceId'] in instances):
            raise RuntimeError('normal task input assignment is malformed or ambiguous')
        indexes.add(task['index'])
        instances.add(task['instanceId'])
        identities.append((task['index'], task['instanceId'], task['taskType']))
    return tuple(identities)


def task_navigation_guard(task):
    """Bind navigation to one unchanged, incomplete own-task receipt."""
    if (not isinstance(task, dict) or type(task.get('index')) is not int or task['index'] < 0
            or type(task.get('instanceId')) is not int or type(task.get('step')) is not int
            or task['step'] < 0 or task.get('complete') is not False
            or type(task.get('taskType')) is not str or not task['taskType']):
        raise RuntimeError('selected task state unavailable during approach')
    expected = {key: task[key] for key in ('index', 'instanceId', 'taskType', 'step')}
    destination = None

    def guard(snapshot):
        nonlocal destination
        tasks = snapshot.get('tasks') if isinstance(snapshot, dict) else None
        items = tasks.get('items') if isinstance(tasks, dict) else None
        if not isinstance(items, list):
            raise RuntimeError('selected task state unavailable during approach')
        if 'protocol' in (snapshot.get('bridge') or {}):
            normal_task_assignment(snapshot)
        matches = [item for item in items if isinstance(item, dict)
                   and type(item.get('index')) is int and item['index'] == expected['index']]
        instances = [item for item in items if isinstance(item, dict)
                     and type(item.get('instanceId')) is int and item['instanceId'] == expected['instanceId']]
        if (len(matches) != 1 or len(instances) != 1 or matches[0] is not instances[0]
                or type(matches[0].get('step')) is not int
                or any(matches[0].get(key) != value for key, value in expected.items())
                or matches[0].get('complete') is not False):
            raise RuntimeError('selected task changed during approach')
        kind = expected['taskType']
        if destination is not None or 'protocol' in (snapshot.get('bridge') or {}):
            from focused_task_support import FIXED_STATIONS, fixed_binding, fixed_catalog
            if kind in FIXED_STATIONS:
                current = fixed_binding(snapshot, matches[0])
                # A genuinely empty initial list still permits the existing
                # route to the task room. Never chase a mismatched console.
                if ((destination is not None and current != destination)
                        or current is None and fixed_catalog(snapshot) != []):
                    from task_runtime import TaskConsoleUnavailable
                    raise TaskConsoleUnavailable('selected console changed during task approach')
                destination = current
                return
        if kind in ('DivertPower', 'UploadData') and (
                destination is not None or 'protocol' in (snapshot.get('bridge') or {})):
            if kind == 'UploadData':
                from data_task_stage import focused_binding as binding
                label = 'Data'
            else:
                from focused_task_support import power_binding as binding
                label = 'Divert Power'
            current = binding(snapshot, matches[0])
            if ('protocol' not in (snapshot.get('bridge') or {})
                    or matches[0].get('room') != task.get('room') or current is None
                    or destination is not None and current != destination):
                raise RuntimeError(f'{label} destination changed during approach')
            destination = current
    return guard


def require_same_task(before, after):
    """Validate identity without coercion; Unity instance IDs may be negative."""
    if not isinstance(before, dict) or not isinstance(after, dict):
        raise RuntimeError('Task entry unavailable; completion remains unverified.')
    for task in (before, after):
        if (type(task.get('instanceId')) is not int
                or type(task.get('index')) is not int or task['index'] < 0
                or type(task.get('taskType')) is not str or not task['taskType']):
            raise RuntimeError('Task identity unavailable; completion remains unverified.')
    if any(before[key] != after[key] for key in ('instanceId', 'index', 'taskType')):
        raise RuntimeError('Task identity changed; completion remains unverified.')
    return after


def current_worker_task(before, tasks):
    """Return a unique latest row for collection, or withhold worker credit."""
    items = tasks.get('items') if isinstance(tasks, dict) else None
    if not isinstance(items, list) or not isinstance(before, dict):
        return None
    current = None
    for item in items:
        if not isinstance(item, dict):
            return None
        if (item.get('index') == before.get('index')
                or item.get('instanceId') == before.get('instanceId')):
            if current is not None:
                return None
            try:
                current = require_same_task(before, item)
            except RuntimeError:
                return None
    return current


def require_task_receipt(before, after):
    """Require typed, monotonic own-task progress, without inferring any input effect.

    A stable instance is not a reset-generation receipt. Regressions must stop
    the current attempt; they cannot authorize replay or fresh puzzle answers.
    """
    require_same_task(before, after)
    for task in (before, after):
        if type(task.get('step')) is not int or task['step'] < 0:
            raise RuntimeError('Task step unavailable; completion remains unverified.')
        if type(task.get('complete')) is not bool:
            raise RuntimeError('Task completion receipt unavailable; completion remains unverified.')
    if after['step'] < before['step'] or before['complete'] and not after['complete']:
        raise RuntimeError('Task progress regressed; completion remains unverified.')
    return after


def observed_task_progress(before, after):
    try:
        require_task_receipt(before, after)
    except RuntimeError:
        return None
    if after['complete']:
        return 'completed'
    if after['step'] > before['step']:
        return 'progressed'
    return None
