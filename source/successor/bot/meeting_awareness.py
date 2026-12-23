from __future__ import annotations

from bridge_compatibility import SOURCE_BRIDGE_VERSION

MEETING_TELEMETRY_VERSION = 1
DEFAULT_VOTE_ACTION_PORT = 47784
GUARDED_VOTE_TELEMETRY_VERSION = 2


def meeting_telemetry_available(state: dict) -> bool:
    bridge = state.get("bridge") or {}
    version = bridge.get("meetingTelemetryVersion")
    return type(version) is int and version >= MEETING_TELEMETRY_VERSION


def meeting_snapshot(state: dict) -> dict:
    return dict(state.get("meeting") or {})


def meeting_active(state: dict) -> bool:
    return meeting_snapshot(state).get("active") is True


def _player_id(value):
    return type(value) is int and 0 <= value <= 254


def _public_results(meeting):
    return (meeting.get("active") is True and meeting.get("resultsPublished") is True
            and meeting.get("canVote") is False
            and meeting.get("phase") in ("Results", "Proceed", "Proceeding"))


def _current(state):
    return (state.get("bridge") or {}).get("version") == SOURCE_BRIDGE_VERSION


def _eligible(row, current):
    # Older recordings lack the extra life and disconnect fields. Reject any
    # contrary observation, and require both facts on the current bridge.
    return (row.get("eligible") is True and row.get("alive", not current) is True
            and row.get("disconnected", current) is False)


def focused_participant(state):
    """Only the current bridge's own observed living crewmate can participate."""
    player, game, role, meeting = (state.get(key) for key in ('self','game','role','meeting'))
    if not all(isinstance(row,dict) for row in (player, game, role, meeting)):
        return False
    owner = player.get('id')
    token = meeting.get('meetingToken')
    round_token = role.get('roundContextToken')
    if not (state.get('ready') is True and _current(state)
            and game.get('meeting') is True and game.get('started') is True
            and game.get('clientState') == 'Started' and game.get('lobby') is False
            and player.get('alive') is True and player.get('connected') is True
            and player.get('disconnected') is not True and _player_id(owner)
            and _player_id(meeting.get('localPlayerId')) and meeting['localPlayerId'] == owner
            and meeting.get('active') is True and meeting.get('localEligible') is True
            and isinstance(token,str) and token.strip()
            and _player_id(role.get('localPlayerId')) and role['localPlayerId'] == owner
            and role.get('available') is True and role.get('localEligible') is True
            and type(role.get('version')) is int and role['version'] == 3
            and role.get('visibility') == 'local' and role.get('subRoles') == []
            and role.get('roleName') == role.get('roleId') == role.get('faction') == 'Crewmate'
            and role.get('adapterStatus') == 'focused-own-visible-panel'
            and role.get('compatibilityStatus') == 'focused-plain-crew'
            and isinstance(round_token,str) and round_token.strip()):
        return False
    return any(row['playerId'] == owner and _eligible(row, True) for row in meeting_players(state))


def _accepting_votes(state, meeting):
    current = _current(state)
    if current:
        local = next((p for p in meeting_players(state)
                      if p["playerId"] == meeting.get("localPlayerId")), None)
        if not local or not _eligible(local, True) or local.get("hasVoted") is not False:
            return False
    return (meeting.get("active") is True and meeting.get("phase") == "NotVoted"
            and _player_id(meeting.get("localPlayerId"))
            and meeting.get("localEligible") is True and meeting.get("localHasVoted") is False
            and meeting.get("canVote") is True
            and meeting.get("resultsPublished", current) is False)


def vote_action_port(state: dict) -> int:
    bridge = state.get("bridge") or {}
    return int(bridge.get("voteActionPort", DEFAULT_VOTE_ACTION_PORT))


def meeting_players(state: dict) -> list[dict]:
    meeting = meeting_snapshot(state)
    if meeting.get("active") is not True:
        return []
    rows = meeting.get("players")
    if not isinstance(rows, list) or len(rows) > 255:
        return []
    seen = set()
    players: list[dict] = []
    for raw in rows:
        if not isinstance(raw, dict) or not _player_id(raw.get("playerId")) or raw["playerId"] in seen:
            return []
        seen.add(raw["playerId"])
        player = {"playerId": raw["playerId"]}
        for key in ("alive", "eligible", "disconnected", "hasVoted"):
            if key in raw:
                player[key] = raw[key] if type(raw[key]) is bool else None
        if raw.get("nameVisibility") == "observed" and type(raw.get("name")) is str:
            player["name"] = raw["name"][:80]
            player["nameVisibility"] = "observed"
        players.append(player)
    players.sort(key=lambda player: player["playerId"])
    return players


def _vote_controls(state: dict):
    """Return enabled destinations, keeping pre-protocol recordings separate."""
    if 'protocol' not in (state.get('bridge') or {}):
        return True, None
    meeting = meeting_snapshot(state)
    controls = meeting.get('voteControls')
    if (type(controls) is not dict or set(controls) != {'version','skip','players'}
            or type(controls['version']) is not int or controls['version'] != 1
            or type(controls['skip']) is not bool or type(controls['players']) is not list
            or len(controls['players']) > 63):
        return False, set()
    ids = controls['players']
    if any(not _player_id(i) for i in ids) or len(set(ids)) != len(ids):
        return False, set()
    rows = meeting_players(state)
    owner = meeting.get('localPlayerId')
    if (not rows or len(rows) > 64 or not _accepting_votes(state, meeting)
            or not focused_participant(state)
            or not set(ids).issubset({p['playerId'] for p in rows if p['playerId'] != owner})):
        return False, set()
    return controls['skip'], set(ids)


def _enabled_players(state: dict, enabled) -> list[int]:
    meeting = meeting_snapshot(state)
    local_id = meeting.get("localPlayerId")
    if not _player_id(local_id):
        return []
    current = _current(state)
    return [
        player["playerId"]
        for player in meeting_players(state)
        if player["playerId"] != local_id and _eligible(player, current)
        and (enabled is None or player['playerId'] in enabled)
    ]


def eligible_vote_targets(state: dict) -> list[int]:
    # CompatibleBridge uses the living roster for scene identity. Button
    # changes revoke individual choices, not the entire controller session.
    return _enabled_players(state, None)


def skip_available(state: dict) -> bool:
    return _vote_controls(state)[0]


def allowed_vote_choices(state: dict) -> list[str]:
    skip, enabled = _vote_controls(state)
    return (['skip'] if skip else []) + [f"player:{i}" for i in _enabled_players(state, enabled)]


def validate_vote_choice(state: dict, choice: object) -> str:
    normalized = str(choice or "").strip().lower()
    if normalized not in allowed_vote_choices(state):
        raise ValueError(f"vote choice {choice!r} is not currently eligible")
    return normalized


def vote_request_payload(choice: str) -> dict:
    if choice == "skip":
        return {"action": "cast_vote", "target": "skip"}
    if choice.startswith("player:"):
        return {
            "action": "cast_vote",
            "targetPlayerId": int(choice.split(":", 1)[1]),
        }
    raise ValueError(f"invalid vote choice {choice!r}")


def meeting_summary(state: dict) -> dict:
    meeting = meeting_snapshot(state)
    active = meeting.get("active") is True
    return {
        "available": meeting_telemetry_available(state),
        "active": active,
        "phase": meeting.get("phase") or "none" if active else "none",
        "reporterId": meeting.get("reporterId") if active else None,
        "localPlayerId": meeting.get("localPlayerId") if active else None,
        "localEligible": active and meeting.get("localEligible") is True,
        "localHasVoted": active and meeting.get("localHasVoted") is True,
        "canVote": _accepting_votes(state, meeting),
        "votesRemaining": int(meeting.get("votesRemaining", 0)) if active else 0,
        "resultsPublished": _public_results(meeting),
        "players": meeting_players(state),
        # Older bridges may include named ballots even when voting is anonymous.
        "results": [],
        "lastVoteResult": meeting.get("lastVoteResult") or "never",
    }



def focused_vote_targets(state: dict) -> dict:
    """Bind eligible IDs to exactly the public names used for vote evidence."""
    import social_reasoning
    eligible = _enabled_players(state, _vote_controls(state)[1])
    if not eligible:
        return {}
    rows = social_reasoning.public_meeting(state)['players']
    if len(rows) != len(state['meeting']['players']):
        return {}  # A truncated roster cannot establish name uniqueness.
    names = {row['playerId']: row['name'] for row in rows}
    groups = {}
    for player_id, name in names.items():
        key = name.strip().casefold()
        if key:
            groups.setdefault(key, set()).add(player_id)
    return {f'player:{i}': (names[i], frozenset(groups.get(names[i].strip().casefold(), ())))
            for i in eligible}


def guarded_vote_context(original: dict, current: dict):
    """Bind a proposal to its original meeting and recheck current eligibility.

    V1 telemetry remains readable/previewable but cannot authorize execution.
    The bridge checks this token again when it dequeues the vote.
    """
    from wire_protocol import require_conversation
    intent = require_conversation(original, current, 'cast_vote')
    import changeling_skill
    changeling_skill.conversation_guard(original, current)
    before = meeting_snapshot(original)
    now = meeting_snapshot(current)
    for snapshot in (original, current):
        bridge = snapshot.get('bridge') or {}
        if 'protocol' in bridge:
            if not focused_participant(snapshot):
                raise RuntimeError('focused meeting participant unavailable')
            port = bridge.get('voteActionPort')
            if type(port) is not int or port != DEFAULT_VOTE_ACTION_PORT:
                raise RuntimeError('focused vote endpoint unavailable')
        version = bridge.get("meetingTelemetryVersion")
        if type(version) is not int or version < GUARDED_VOTE_TELEMETRY_VERSION:
            raise RuntimeError("guarded vote telemetry unavailable; rebuild and relaunch the bridge")
    token = before.get("meetingToken")
    local_id = before.get("localPlayerId")
    if not isinstance(token, str) or not token.strip() or not _player_id(local_id):
        raise RuntimeError("missing original meeting identity")
    if now.get("meetingToken") != token or now.get("localPlayerId") != local_id:
        raise RuntimeError("stale meeting context; discard the proposal and decide again")
    for snapshot, meeting in ((original, before), (current, now)):
        if meeting.get("active") is not True or meeting.get("localEligible") is not True:
            raise RuntimeError("local player is not eligible in an active meeting")
        if not _accepting_votes(snapshot, meeting):
            raise RuntimeError("meeting is not accepting this vote")
    import social_reasoning
    return intent, token, local_id, social_reasoning.guarded_token(original,current)


def guarded_vote_payload(original: dict, current: dict, choice: str) -> dict:
    intent, token, local_id, role_token = guarded_vote_context(original, current)
    validated = validate_vote_choice(original, choice)
    validated = validate_vote_choice(current, validated)
    if validated != 'skip' and 'protocol' in original['bridge']:
        target = focused_vote_targets(original).get(validated)
        if target is None or target != focused_vote_targets(current).get(validated):
            raise RuntimeError('public vote target changed')
    payload = vote_request_payload(validated)
    if intent is not None:payload['intentToken']=intent
    if role_token is not None:payload["roleContextToken"]=role_token
    payload.update(meetingToken=token, localPlayerId=local_id,
                   stateObservedAtUnixMs=(current.get("bridge") or {}).get("stateObservedAtUnixMs"))
    return payload
