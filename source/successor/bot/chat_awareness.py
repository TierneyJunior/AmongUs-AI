from __future__ import annotations

CHAT_TELEMETRY_VERSION = 1


def chat_telemetry_available(state: dict) -> bool:
    bridge = state.get("bridge") or {}
    return int(bridge.get("chatTelemetryVersion", 0)) >= CHAT_TELEMETRY_VERSION


def chat_snapshot(state: dict) -> dict:
    return dict(state.get("chat") or {})


def chat_messages(state: dict, *, limit: int | None = None) -> list[dict]:
    # Raw callbacks are not proof of public rendered conversation. The native
    # producer is explicitly unavailable, so there are no runtime chat triggers.
    import memory_provenance
    return memory_provenance.public_chat(state, limit=32 if limit is None else limit)['messages']


def unread_since(state: dict, last_seq: int) -> list[dict]:
    return [
        message
        for message in chat_messages(state)
        if int(message.get("seq", 0)) > int(last_seq)
    ]


def local_visible_messages(state: dict, envelope=None, *, limit: int = 12) -> list[dict]:
    """Separate historical own-visible content; never raw callbacks/public speech."""
    import memory_provenance
    bound = max(0, min(limit, 12)) if type(limit) is int else 0
    messages = memory_provenance.project(state, envelope)['localVisibleChat']
    return messages[-bound:] if bound else []


class LocalVisibleCursor:
    """One prompt opportunity per admitted record, without leaking record IDs.

    Only already verified projections enter here. Unlike the native public-chat
    cursor, its rows do not imply any speaker identity, audience or reply target.
    """
    def __init__(self):
        self._seen = set()

    @staticmethod
    def _key(item):
        return (item['observedAtUnixMs'], item['observationSequence'], item['displayedLabel'],
                item['displayedBody'], item['origin'], item['audience'], item['authorship'])

    def unread(self, state, envelope=None):
        if len(self._seen) >= 2048: return []
        return [item for item in local_visible_messages(state, envelope) if self._key(item) not in self._seen]

    def consume(self, items):
        for item in items:
            if len(self._seen) >= 2048: break
            self._seen.add(self._key(item))


def chat_context(state: dict) -> str:
    chat = chat_snapshot(state)
    context = str(chat.get("context") or "").strip().lower()
    if context:
        return context

    game = state.get("game") or {}
    if bool(game.get("meeting")):
        return "meeting"
    if bool(game.get("started")):
        return "game"
    return "lobby_or_menu"


def summarize_chat(state: dict, *, limit: int = 8) -> dict:
    messages = chat_messages(state, limit=limit)
    return {
        "available": chat_telemetry_available(state),
        "context": chat_context(state),
        "state": chat_snapshot(state).get("state"),
        "totalSeen": int(chat_snapshot(state).get("totalSeen", 0)),
        "messages": [
            {
                "seq": int(message.get("seq", 0)),
                "kind": message.get("kind") or "message",
                "senderId": message.get("senderId"),
                "senderName": message.get("senderName") or "",
                "text": message.get("text") or "",
                "context": message.get("context") or "",
            }
            for message in messages
        ],
    }


def current_context_messages(state: dict) -> list[dict]:
    """Use stamped records to avoid replaying earlier conversations as triggers."""
    token = chat_snapshot(state).get("executionContextToken")
    context = chat_context(state)
    return [message for message in chat_messages(state)
            if (message.get("executionContextToken") == token if token else
                not message.get("context") or message.get("context") == context)]


def chat_cursor_key(state: dict) -> tuple[str, str, str] | None:
    bridge = state.get("bridge") or {}
    chat = chat_snapshot(state)
    session = bridge.get("stateSession")
    token = chat.get("executionContextToken")
    if (state.get("ready") is not True or not chat.get("available")
            or not isinstance(session, str) or not session.strip()
            or not isinstance(token, str) or not token.strip()):
        return None
    return session, token, chat_context(state)


class ChatCursor:
    """Consume only the snapshot actually considered, not a later send refresh."""
    def __init__(self, state: dict) -> None:
        self.key = chat_cursor_key(state)
        self.last_seq = self._latest(state) if self.key is not None else 0

    @staticmethod
    def _latest(state: dict) -> int:
        return max((int(item.get("seq", 0)) for item in chat_messages(state)), default=0)

    def observe(self, state: dict) -> int | None:
        key = chat_cursor_key(state)
        if key is None:
            # Base/enhanced telemetry can be read before chat postfixes run.
            # A partial snapshot is not a conversation/session transition.
            return None
        if self.key is None:
            # If startup read was partial, skip backlog at first usable read.
            self.key = key
            self.last_seq = self._latest(state)
        elif key != self.key:
            self.key = key
            self.last_seq = 0
        return self.last_seq

    def consume(self, considered: dict) -> None:
        if self.key is not None and chat_cursor_key(considered) == self.key:
            self.last_seq = max(self.last_seq, self._latest(considered))
