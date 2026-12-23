# Local changes

## Windows client receive shutdown

- Treat OperationAborted on a pending UDP receive as expected once the
  client has begun physical close. Windows may report this socket error
  before the receive token is canceled. Keep waiting for the receive task.
- Preserve errors before physical close, other socket errors and failures
  on send, callbacks and resource release. No server or wire changes.

## ehr-client-lifecycle.1, 2026-10-17

- Bound the real client ingress channel and fail closed on invalid ingress/overflow.
- Replace client async-void timers and nested worker tasks with one joined receive/parser/maintenance lifetime, cancellable connect deadline, irreversible terminal state and observable async quiescence.
- Add internal fake datagram/monotonic clock/consumer pause seams for tests of the actual production path.
- Retire client reliable/ping records without static pooling; publish fully initialized bytes and retain immutable in-flight resend snapshots.
- Preserve server/listener behavior under default branches and preserve all upstream source/license provenance.
- Pin external dependency constraints exactly; give both local assemblies explicit identities and disable packaging in both projects.

Known limits remain: no total-memory claim, no server lifecycle repair, no live transport enablement and no proof of game/EHR admission.

## Owned cleanup follow-up, 2026-10-17

- Separate immediate logical revocation, close invocation and actual owned completion.
- Allow one fixed 250 ms, best-effort bare Disconnect courtesy only for connected normal operator shutdown. Preserve close-first abortive failure/overload/cancellation paths and later abort escalation.
- Join actual courtesy I/O and notification/deadline workers after the close deadline; never turn hung I/O into successful completion.
- Own the public connect observer/cancellation-registration lifetime as well as its core worker. Attempt every independent resource release and report cleanup faults after actual drain.
- Forward real source completion through the adapter; join controller observers; block reconnect until successful drain.
- Reserve ordinary connect/send ownership before invoking native/driver synchronous prefixes outside admission locks. External stop can proceed while prefixes remain held; same-thread reentrant controller cleanup still defers until its prefix returns. Previously admitted submission races remain genuinely owned.
- Retain original upstream/license identities, project identities, package constraints and four genuine lockfiles.

The follow-up has no live execution evidence. New source/tests require hosted locked CI on their exact reviewed head. A returned courtesy send never confirms delivery or remote removal.

## Connected bootstrap replay host, 2026-10-20

- Add the explicit `HeadlessRuntimeHost` friend assembly for fake-injected source construction. It is not a general connection interface: only fixed synthetic replay and self-test modes are recognized, unknown modes fail before driver allocation, and the host replaces the live factory with a throwing counter before use.
- Keep source algorithms, public live gates, package versions and existing lock receipts unchanged. Update the cumulative local patch and full 61-file manifest; reverse and forward replay preserve every original identity.
- The sidecar traverses actual source/client, adapter, controller and reducer using bounded fake datagrams. This is source-model integration evidence, not native PC19 bootstrap or gameplay compatibility evidence.
