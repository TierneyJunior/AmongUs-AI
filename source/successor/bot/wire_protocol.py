"""Versioned profile admission; installed interfaces are not gameplay certification."""
CAPABILITIES = frozenset({'state','movement','task_console','task_step','chat','vote',
                         'repair','visible_players','visible_bodies','experimental_roles'})
FEATURES = {
    'continuous_session': ('state',), 'native_intents': ('state',),
    'guarded_freshness': ('state',), 'basic_movement': ('movement',),
    'movement_ack': ('movement',), 'guarded_tasks': ('task_console','task_step'),
    # These hooks carry the two endpoints. The v4 status must separately
    # advertise the observation-only route before navigation and Use.
    'scan_observation': ('state','movement','task_console','task_step'),
    'shields_input': ('task_step',), 'data_transfer_input': ('task_step',),
    'send_chat': ('state','chat'), 'cast_vote': ('state','vote'),
    'repairs': ('repair',), 'social_strategy': ('chat','vote'),
}

def require_protocol(state, feature='continuous_session'):
    bridge = state.get('bridge') if type(state) is dict else None
    wire = bridge.get('protocol') if type(bridge) is dict else None
    if type(wire) is not dict or set(wire) != {'major','minor','profile','qualification','capabilities'}:
        raise RuntimeError('wire-protocol-missing-or-malformed')
    if type(wire['major']) is not int or wire['major'] != 1 or type(wire['minor']) is not int or wire['minor'] != 1:
        raise RuntimeError('wire-protocol-version-unsupported')
    if wire['profile'] != 'focused-beta-development' or wire['qualification'] != 'unverified':
        raise RuntimeError('wire-profile-unsupported')
    caps = wire['capabilities']
    if type(caps) is not dict or set(caps) != CAPABILITIES or any(type(v) is not bool for v in caps.values()):
        raise RuntimeError('wire-capabilities-malformed')
    if caps['experimental_roles']:
        raise RuntimeError('wire-experimental-roles-refused')
    required = FEATURES.get(feature)
    if required is None or not all(caps[name] for name in required):
        raise RuntimeError('wire-capability-unavailable: ' + str(feature))
    return wire


def require_conversation(original, current, feature):
    """Return the current worker's intent only on a guarded focused bridge."""
    from bridge_compatibility import SOURCE_BRIDGE_VERSION
    bridges = [snapshot.get('bridge') or {} for snapshot in (original, current)]
    if any(type(b) is not dict for b in bridges):
        raise RuntimeError('wire-bridge-malformed')
    if any('protocol' in b or b.get('version') == SOURCE_BRIDGE_VERSION for b in bridges):
        if any(b.get('version') != SOURCE_BRIDGE_VERSION for b in bridges):
            raise RuntimeError('wire-bridge-version-changed')
        require_protocol(original, feature)
        require_protocol(current, feature)
        import native_intent
        for snapshot in (original,current):
            version = snapshot['bridge'].get('socialIntentVersion')
            if type(version) is not int or version != 1 or native_intent.token(snapshot) is None:
                raise RuntimeError('social intent unavailable on this bridge')
        # Launch can rotate the token after planning. Use only the fresh
        # worker read. The generation lock still fences the actual send.
        return native_intent.token(current)
    return None


def hello(nonce):
    import re
    if type(nonce) is not str or re.fullmatch('[0-9a-f]{32}',nonce) is None:
        raise ValueError('invalid handshake nonce')
    return {'type':'hello','major':1,'minor':1,'client':'ehr-ai-controller',
            'profile':'focused-beta-development','nonce':nonce}

def require_hello_ack(value,nonce):
    expected={k:v for k,v in hello(nonce).items() if k!='client'}
    expected.update(type='hello_ack',ok=True)
    if type(value) is not dict or set(value)!=set(expected) or any(
            type(value[k]) is not type(v) or value[k]!=v for k,v in expected.items()):
        raise RuntimeError('wire-handshake-refused')
