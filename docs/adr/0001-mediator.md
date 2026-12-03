# 0001. Mediator library for request dispatch, pipeline behaviours and notifications

- Status: Proposed
- Date: 2026-12-03
- Deciders: pending (human approval required)
- Accepted on: `<date>` by `<decider>` (fill in when a human approves; then change Status to Accepted)

## Context

`.devflow/config.md` lists `Mediator` under "Patterns to use". The library originally requested was
MediatR, but MediatR moved to a commercial licence (Lucky Penny Software) starting with v13. Cotejo
is a financial product used commercially, so the licence must be settled before any handler is
written.

Requirements the chosen option must meet:

- Request/response dispatch for commands and queries in `Cotejo.Application`.
- Pipeline behaviours are required: validation (FluentValidation, see ADR-0005), structured
  logging/OpenTelemetry, and transaction/Outbox handling.
- Notifications (publish to many handlers) are needed to dispatch domain events.
- Targets `net10.0` and is maintained.
- Layering (ADR-0004): only `Cotejo.Application` references the mediator package. `Cotejo.Api`
  reaches it transitively for DI registration and `ISender`-style calls. `Cotejo.Domain` never
  references it.
- Domain events are our own `IDomainEvent` interface in `Cotejo.Domain`, never the library's
  `INotification`. Application adapts `IDomainEvent` to the library's notification mechanism.
- Any licence key (if a commercial option is chosen) comes from configuration/user-secrets and is
  never committed.

## Criteria

| Option | Licence for commercial use (financial product) and cost | Maintained / supports net10 | Cost to migrate away later | Layer allowed to reference it |
|---|---|---|---|---|
| MediatR 13+ | Commercial (Lucky Penny Software). Paid licence for commercial use; a free/community tier exists for some organisations. Exact tiers, revenue thresholds and prices: **to verify** | Yes, actively maintained; net10 support **to verify** | Low-medium: API is the de-facto standard, other libraries mimic it | `Application` only |
| MediatR 12.x (pinned) | Apache-2.0, free. Last Apache-2.0 line | Frozen: no new features, security or net10-specific fixes expected. Runs on net10 via netstandard/net target **to verify** | Low-medium (same API as above); but we carry an unmaintained dependency until we migrate | `Application` only |
| `Mediator` (source-generated, martinothamar/Mediator) | MIT, free | Maintained; net10 support **to verify** against current release | Medium: interfaces are MediatR-like but return `ValueTask`, use source generation and different DI registration | `Application` only (source generator package, plus abstractions) |
| Wolverine (JasperFx) | MIT, free (commercial support optional) | Maintained; net10 support **to verify** | High: Wolverine is a full messaging framework (convention-based handlers, its own outbox, transports) and would shape `Transport` and `Data` too | Would leak beyond `Application` (hosting in `Api`, transports/outbox in infrastructure) |
| Own dispatcher | Our code, no licence cost | Maintained by us; net10 by definition | Low: it is ours; replacing it with a library later is a mechanical change | `Application` (abstractions + implementation) |

## Decision

**Recommendation (pending human approval): use the source-generated `Mediator` library (MIT).**

Reasons:

- MIT licence: no cost and no licence key to manage for a commercial financial product.
- Supports everything required: requests/commands/queries, pipeline behaviours
  (`IPipelineBehavior<,>`), and notifications with multiple handlers.
- Source generation removes reflection at dispatch time and reports missing handlers at compile
  time.
- API shape is close to MediatR, which keeps migration cost moderate in either direction.

Fallback if the human rejects a third-party mediator: own dispatcher (small, but we own pipeline
ordering, notification fan-out and DI scanning).

Not recommended:

- MediatR 12.x pinned: frozen, so we would start the project on an unmaintained dependency.
- MediatR 13+: introduces licence cost and licence-key handling for no capability we need beyond
  the MIT alternative.
- Wolverine: far larger scope than a mediator; it would effectively decide the messaging/Outbox
  design, which belongs in a separate ADR if ever wanted.

The exact package IDs and version to pin (e.g. abstractions + source generator packages) are
**to verify** on nuget.org by the human/installing task, and recorded here when Accepted.

Accepted on: `<date>` by `<decider>` — option chosen: `<option>`.

## Alternatives considered

- **MediatR 13+ (commercial)**: best-known API, maintained; rejected in the recommendation because
  of licence cost and key management for a commercial product.
- **MediatR 12.x pinned (last Apache-2.0)**: free and familiar; frozen, so security fixes and new
  runtime support are not guaranteed.
- **`Mediator` (source-generated, MIT)**: recommended.
- **Wolverine (MIT)**: capable (includes its own outbox), but a framework, not a library; overlaps
  with `Transport`/`Data` responsibilities and ADR-0004 layering.
- **Own dispatcher**: zero dependency; costs us the effort of writing and testing pipeline and
  notification plumbing.

## Consequences

- Handlers, requests and pipeline behaviours live in `Cotejo.Application` only. `Cotejo.Api`
  sends requests through the mediator interface and maps results to ProblemDetails (ADR-0002).
- Pipeline behaviours to be implemented in follow-up tasks, in this order (outermost first):
  logging/tracing, validation, transaction/Outbox.
- With `Mediator`: handlers return `ValueTask<T>`; registration uses the generated
  `AddMediator(...)` extension called from `AddApplication()`; the source generator must see all
  handlers (they stay in the `Application` assembly).
- Domain events: `Cotejo.Domain` defines `IDomainEvent`; `Cotejo.Application` wraps them in a
  library notification (e.g. a generic `DomainEventNotification<TEvent>`) or dispatches them via a
  small adapter. `Domain` stays free of mediator types.
- If a commercial option (MediatR 13+) is chosen instead: the licence key is read from
  configuration/user-secrets (never committed), and the licence cost must be approved.
- Migration away later: handler and behaviour signatures change; keep handlers thin and the
  number of library types used in handlers small to limit that cost.

## Open questions (human to resolve before acceptance)

- Which option is chosen.
- Exact package IDs and version to pin, and confirmation of net10 support, checked on nuget.org.
- If MediatR 13+: licence tier, price and whether Cotejo qualifies for any free tier.
