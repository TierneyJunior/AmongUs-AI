# Bounded offline lightweight-peer protocol prerequisite

## Status and scope

This is original .NET 8 code implementing a **buffer-only, source-pinned protocol subset** and a transactional offline session model. It is not an executable multiplayer client, a transport adapter, a connection attempt, or evidence of an EHR-compatible bot. It contains no network I/O, authentication, timers, threads, process launch, game loading, model loading or install steps. It does not plug into the bridge, scheduler, policy or action registry.

All test traffic is an explicitly synthetic offline fake-server transcript. Goldens were independently constructed from the public source layouts, not captured from a real session. Tests call the production library through a project reference; no parallel mock of its state machine is being tested instead. Static Python tests validate fixture/source invariants only and do not compile or execute C#.

The initial authoring workspace has no .NET SDK. Local C# compilation and its executable tests were **not run** there. The exact new revision must pass the separately configured hosted .NET 8 build and console test before its offline behavior is considered verified. None of these checks establishes live acceptance. No live connection or game testing is authorized before October 20, 2026.

## Pins and provenance

- Protocol reference: [Impostor 1.10.9, revision `703915f06fcfd17bc8804d36dd67655671a66cf2`](https://github.com/Impostor/Impostor/tree/703915f06fcfd17bc8804d36dd67655671a66cf2). Its server/API source is GPL-3.0; it is referenced for protocol facts. No source file, implementation body, binary, package or asset from that repository is vendored or executed here, and this change does not alter the repository's licensing.
- Transport framing reference: [Impostor.Hazel 1.0.1, revision `afbf4e4330275c18caf4af688b8f9336c756331e`](https://github.com/Impostor/Impostor.Hazel/tree/afbf4e4330275c18caf4af688b8f9336c756331e), MIT. This slice has **no third-party package dependency**. It implements original bounded byte codecs, not a copy of Hazel's reliability/connection implementation. If a later reviewed live adapter uses the maintained package, pin exactly `Impostor.Hazel/1.0.1`, preserve its MIT notice, and independently review its connection lifecycle.
- EHR compatibility context only: [EHR 8.0.3 revision `ce23f0d050f617a59507e5bb0fbfff751d4b5134`, ServerVersionPatch](https://github.com/Gurge44/EndlessHostRoles/blob/ce23f0d050f617a59507e5bb0fbfff751d4b5134/Patches/ServerVersionPatch.cs). The online-only revision offset of 25 is **not enabled**. A local path does not add that offset. No claim is made that changing the number enables compatible admission, authentication, role RPCs or gameplay.

The inspected [CompatibilityManager](https://github.com/Impostor/Impostor/blob/703915f06fcfd17bc8804d36dd67655671a66cf2/src/Impostor.Server/Net/Manager/CompatibilityManager.cs) maps `GameVersion(2026,7,20) = 50663600` to PC version 19.0 / build 7489. It is not derived from the `AmongUs.GameLibs.Steam/2026.9.29` package name. The pinned server profile used here expects server-owned NetworkedPlayerInfo objects (owner `-4`). Host-authoritative information and EHR mod flags require separate explicit profile/authority work; this implementation refuses them. It does not change any server configuration or disable authentication/anti-cheat to make a transcript pass.

## Source-to-code map

All Impostor links below are pinned to the revision above.

| Implementation | Source evidence | Scope |
| --- | --- | --- |
| `BoundedWire` | [Hazel MessageReader](https://github.com/Impostor/Impostor.Hazel/blob/afbf4e4330275c18caf4af688b8f9336c756331e/Hazel/MessageReader.cs), [MessageWriter](https://github.com/Impostor/Impostor.Hazel/blob/afbf4e4330275c18caf4af688b8f9336c756331e/Hazel/MessageWriter.cs) | uint16 little-endian body length, byte tag, little-endian fixed fields, base128 unsigned and signed-as-uint32 integers, UTF-8 byte-count strings. Signed integers are not ZigZag. |
| `HazelEnvelopeCodec` | [UdpConnection](https://github.com/Impostor/Impostor.Hazel/blob/afbf4e4330275c18caf4af688b8f9336c756331e/Hazel/Udp/UdpConnection.cs), [reliable framing](https://github.com/Impostor/Impostor.Hazel/blob/afbf4e4330275c18caf4af688b8f9336c756331e/Hazel/Udp/UdpConnection.Reliable.cs) | Reliable/Hello nonce is big-endian, unlike message body integers. Hello contributes one Hazel version byte. An ACK admits a nonce alone or a nonce plus its recent-received mask; mask bits indicate received preceding nonces. Only envelope bytes are supported, not reliability machinery. |
| `HelloBody` | [HandshakeC2S](https://github.com/Impostor/Impostor/blob/703915f06fcfd17bc8804d36dd67655671a66cf2/src/Impostor.Api/Net/Messages/C2S/HandshakeC2S.cs), [PlatformSpecificData](https://github.com/Impostor/Impostor/blob/703915f06fcfd17bc8804d36dd67655671a66cf2/src/Impostor.Api/Innersloth/PlatformSpecificData.cs), [Platforms enum](https://github.com/Impostor/Impostor/blob/703915f06fcfd17bc8804d36dd67655671a66cf2/src/Impostor.Api/Innersloth/Data/enums/Platforms.json) | Explicit caller fixture name/platform name, pinned version, last nonce zero, language/chat mode, Steam platform tag 2, crossplay flags, trailing zero. This is private-server UDP protocol, not official service authentication. |
| Join/admission | [Message01JoinGameC2S](https://github.com/Impostor/Impostor/blob/703915f06fcfd17bc8804d36dd67655671a66cf2/src/Impostor.Api/Net/Messages/C2S/Message01JoinGameC2S.cs), [Message07JoinedGameS2C](https://github.com/Impostor/Impostor/blob/703915f06fcfd17bc8804d36dd67655671a66cf2/src/Impostor.Api/Net/Messages/S2C/Message07JoinedGameS2C.cs), [Message10AlterGameS2C](https://github.com/Impostor/Impostor/blob/703915f06fcfd17bc8804d36dd67655671a66cf2/src/Impostor.Api/Net/Messages/S2C/Message10AlterGameS2C.cs), [Game.Incoming](https://github.com/Impostor/Impostor/blob/703915f06fcfd17bc8804d36dd67655671a66cf2/src/Impostor.Server/Net/State/Game.Incoming.cs) | Client ID is assigned only by JoinedGame. There is no separate GetClientID step in this inspected flow. Normal admission includes JoinedGame plus AlterGame privacy in one reliable payload. |
| Relay/spawn/scene/ready/authority | [Game.Data](https://github.com/Impostor/Impostor/blob/703915f06fcfd17bc8804d36dd67655671a66cf2/src/Impostor.Server/Net/State/Game.Data.cs), [Game.Outgoing](https://github.com/Impostor/Impostor/blob/703915f06fcfd17bc8804d36dd67655671a66cf2/src/Impostor.Server/Net/State/Game.Outgoing.cs), [Client](https://github.com/Impostor/Impostor/blob/703915f06fcfd17bc8804d36dd67655671a66cf2/src/Impostor.Server/Net/Client.cs) | Root GameData includes game code, GameDataTo adds target ID; neither proves original sender identity. Nested scene and Ready carry own client ID. Current server checks root host start authority. Component IDs are distinct; component initial frames have tag 1. Despawn removes an individual component. |
| Actor binding | [InnerPlayerControl](https://github.com/Impostor/Impostor/blob/703915f06fcfd17bc8804d36dd67655671a66cf2/src/Impostor.Server/Net/Inner/Objects/InnerPlayerControl.cs), [InnerPlayerInfo](https://github.com/Impostor/Impostor/blob/703915f06fcfd17bc8804d36dd67655671a66cf2/src/Impostor.Server/Net/Inner/Objects/InnerPlayerInfo.cs), [PlayerOutfit](https://github.com/Impostor/Impostor/blob/703915f06fcfd17bc8804d36dd67655671a66cf2/src/Impostor.Api/Innersloth/Customization/PlayerOutfit.cs), [TaskInfo](https://github.com/Impostor/Impostor/blob/703915f06fcfd17bc8804d36dd67655671a66cf2/src/Impostor.Server/Net/Inner/Objects/TaskInfo.cs) | Player spawn type 4 has Control/Physics/Transform order. Info type 11 has one component. Binding requires control owner, info client ID and matching player IDs. The complete serialized Info layout is consumed with bounds, not the server deserializer's task-count cap. |
| Movement | [InnerCustomNetworkTransform](https://github.com/Impostor/Impostor/blob/703915f06fcfd17bc8804d36dd67655671a66cf2/src/Impostor.Server/Net/Inner/Objects/Components/InnerCustomNetworkTransform.cs), [MessageWriterExtensions](https://github.com/Impostor/Impostor/blob/703915f06fcfd17bc8804d36dd67655671a66cf2/src/Impostor.Api/Net/MessageWriterExtensions.cs), [MessageReaderExtensions](https://github.com/Impostor/Impostor/blob/703915f06fcfd17bc8804d36dd67655671a66cf2/src/Impostor.Api/Net/MessageReaderExtensions.cs), [Mathf](https://github.com/Impostor/Impostor/blob/703915f06fcfd17bc8804d36dd67655671a66cf2/src/Impostor.Api/Unity/Mathf.cs) | Initial ushort sequence plus compressed position. Updates use ushort base sequence, packed count, pairs of uint16 coordinates. New modulo distances are 1..32767; stale samples are consumed but ignored. Quantization uses a float intermediate, double scale by 65535, then truncation. Zero is 32767. |

The source locations above are protocol references, not claims that this original subset implements all behavior in those files. The old Impostor.Client.App and obsolete sample handshakes were not executed or copied.

## Local safety policy versus wire facts

- All inputs have fixed bounds: 32 KiB message/datagram, 128 decoded events, 32 total clients, 16 components per spawn, 256 registered components, 4 KiB per component payload, 64 outbound buffers. Info parsing additionally limits outfits to 8 and tasks to 64. These are original narrower limits, not the protocol's universal capacities.
- UTF-8, booleans and varints are canonical. String length is checked before outbound allocation. Unknown tags/prefabs/RPCs, host-owned Info, nonempty physics initialization and unmodeled data fail closed rather than claiming compatibility. Accepting empty physics is an explicitly narrow fixture profile, not proof that every live game uses it.
- A current-epoch protocol rejection latches a fault and clears outbound commands. Parsing/applying a batch is transactional: failed suffixes do not commit admission, component registry, phase, identities or the delivery ordinal. A fresh offline epoch is required afterward.
- Epoch and ordered delivery ordinal are local safety metadata, absent from wire messages. Stale epochs and duplicate ordinals cannot mutate the current state. These checks do not implement Hazel ordering or authenticate stale network datagrams on a reused socket. A later live transport must supply appropriately isolated ordered callbacks; unreliable transform staleness is separately handled by its actual wire sequence.
- The model assumes input supplied by the intended offline server fixture. Relay payloads do not identify their original author. Ownership agreement is structural validation; it is not authentication of a host, a remote client or a server. Server configuration and mod/anti-cheat settings can change what a server validates.
- Local host requests require the server-assigned client ID to equal host ID. Sending a host-start request does not change phase. `StartNotified` means a root start notification was consumed; `ReadyBuffered` means bytes entered memory. Neither means a live round started, readiness was acknowledged, an actor is playable, or an action succeeded. Actual server start completion also depends on complete role delivery, which the optional own-primary observation below does not establish.
- The binding is revoked when any required component or Info disappears. Component despawns are idempotent and component-scoped. A root network ID cannot be reused while residual components of its old group remain.
- `BufferOwnedTransformFixture` is only an offline serialization exercise. It requires consistent own identity, all three player components, Info, start notification and buffered Ready; rejects dead/disconnected/unmodeled role fixtures; uses only the owned transform ID. It does not validate lawful movement, collision, speed, meetings, EHR role resources, true match phase, or observations. It is not available through any runtime action route.
- Nonfinite or out-of-range coordinates are rejected by original client policy instead of source clamping. Unknown/custom role or RPC data does not turn into a playable-state claim. Info role/task/outfit/friend-code/PUID content is never exposed to policy or persisted in logs; snapshots contain structural IDs only.

## Verification commands

From repository root:

```sh
python -m unittest discover -s tools/lightweight_peer_tests -p 'test_*.py' -v
dotnet build tools/lightweight_peer_tests/LightweightPeerTests.csproj --configuration Release --warnaserror
dotnet run --project tools/lightweight_peer_tests/LightweightPeerTests.csproj --configuration Release --no-build
```

No credentials, game files or network connection are required. Standard .NET SDK restore may consult configured package feeds for SDK metadata; the projects reference no external packages. Do not upload `bin`, `obj`, package caches or game assemblies as results.

## Next genuine-peer gates

1. Compile and execute these exact production-linked offline tests in hosted CI. Retain the immutable commit/check evidence and label it offline.
2. Implement and review a real transport adapter separately. Pin the maintained MIT package if used, handle actual Connected/disconnected/error events, reliability/ACK/retransmission/fragmentation/timeout/cancellation, isolate socket epochs and test races. In particular, completion of [UdpClientConnection.ConnectAsync](https://github.com/Impostor/Impostor.Hazel/blob/afbf4e4330275c18caf4af688b8f9336c756331e/Hazel/Udp/UdpClientConnection.cs) alone is not proof of connection: the inspected timer boolean is not itself checked as a successful connection result.
3. Establish the legitimate authorized endpoint and account/auth requirements; confirm the exact version/platform/profile. Do not fabricate authentication fields, bypass checks, alter server security, or guess EHR compatibility from a version offset. Official-service authentication is absent here.
4. Add source-confirmed host-authoritative/EHR ownership and current custom RPCs; model new-peer/host-change/leave/end/meeting/role/death/task/vote flows and all required prefabs. An ordinary full lobby transcript already includes many presently unsupported messages. Do not relax errors into silently successful admission.
5. During the permitted October 20 acceptance window, prove one real server-assigned client, correct ownership, lobby/scene/start/readiness, peer-visible independent legal movement, own role/tasks, normal task/vote/death/end/cleanup and reconnect. Establish actor-local visibility and action authorization before integrating any policy. A compile, Hello/ACK, a buffer count, or a synthetic spawn cannot satisfy this gate.
6. Only after one real client succeeds should two independently isolated clients and resource/population limits be evaluated. There is no full gameplay or all-EHR-role claim here.

## Bounded lobby extension

See [the exact bounded lobby source map and limits](LOBBY_SOURCE_PROVENANCE.md) for the separately reviewed membership, terminal self-removal, empty lobby object, v12 normal options and restricted VoteBan additions. Their observation status grants no role/gameplay capability; the original unsupported live/EHR and policy boundaries still apply.

See [the strict receive-only cosmetic subset](../../docs/PEER_LOBBY_COSMETICS.md)
for seven subsequently evidenced ordinary RPC bodies, exact EHR name-tail opt-in,
current-version source hashes, executed socket-free tests and the still-unresolved
native Hello/Info contract. No native ownership profile or general live gate is
changed by that addition.

## Bounded offline round transition extension

See [the round lifecycle source map and verification limits](../../docs/PEER_ROUND_LIFECYCLE.md) for strict EndGame-prefix decoding, explicit return buffering, WaitForHost, refreshed lobby membership and next-round actor invalidation. `BufferOwnedTransformFixture` now requires the local `RoundEpoch` token. Unmodeled EndGame tails, initial joins into an ended lobby, host migration and all live/EHR acceptance remain unsupported.

## Typed offline actor-fixture controller extension

See [Transport actor fixtures](../../docs/TRANSPORT_ACTOR_FIXTURES.md) for the source-rechecked Ready and owned-transform path through the real controller with fake drivers, typed ActorEpoch admission, monotonic same-batch ownership invalidation, Ready-to-actor binding and actual-attempt sequence generation. This remains an offline serialization route, not a runtime gameplay/action-policy route or native LAN acceptance. Prior C# receipts do not verify this new delta.

## Opt-in offline own-primary-role observation

See [the pinned EHR 8.0.3 source facts, lifecycle and verification boundary](../../docs/PEER_OWN_PRIMARY_ROLE.md). For role observations, immutable `Ehr803OwnPrimaryRole` selection recognizes only two receive-only broadcast bodies; the default rejects all custom RPCs. It retains one own numeric primary observation, discards foreign role values, and revokes fixture output on every own role/add-on mutation. The separately documented [lobby cosmetic subset](../../docs/PEER_LOBBY_COSMETICS.md) includes the narrow EHR name variant under this selection. No add-on inventory, policy capability, outgoing RPC encoder, host-authoritative Info profile, live factory or full EHR support is enabled. New exact-revision C# execution remains required.
