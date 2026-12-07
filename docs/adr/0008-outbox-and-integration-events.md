# 0008. Outbox, relay and integration-event dispatch

- Status: Accepted
- Date: 2026-12-04
- Deciders: João Carlos de Castro Oliveira
- Accepted on: 2026-12-04 by João Carlos de Castro Oliveira

## Context

Spec 0001 (`docs/specs/0001-prepare-modules.md`) says modules talk to each other only through events
via the Outbox, never by calling each other's handlers. ADR-0006 turned that into rules and left the
mechanics to this ADR:

- Section 2: messaging contracts (the integration-event marker and the publishing/outbox port) live
  in the shared kernel namespace `Cotejo.Application.Abstractions`; exact shapes here.
- Section 3: a module's only public surface is `Cotejo.Application.<Module>.IntegrationEvents`
  (immutable, serializable records, no Domain types).
- Section 5: integration events are written to the outbox in the same transaction as the business
  change and delivered asynchronously; the producer's Application layer maps its own domain events
  to its own integration events.
- Section 7: one `CotejoDbContext` for all modules; one PostgreSQL schema per module, plus
  `messaging` for the outbox "(and inbox, if ADR-0008 adds one)"; one migrations history.
- Open questions: outbox table shape, relay, dispatch, idempotency, ordering and replay.

The product's technical spec says PostgreSQL is the queue in v1 (`FOR UPDATE SKIP LOCKED`), behind a
relay interface so that a broker can replace it later, with at-least-once delivery and idempotent
consumers.

Other constraints already decided:

- ADR-0001: the source-generated `Mediator` library (MIT) dispatches requests and notifications.
  Its generated registration uses `ForeachAwaitPublisher`, which calls every notification handler
  one after the other **in the caller's DI scope** and, if any of them fails, throws an
  `AggregateException` after all have run (probed in review against the pinned 3.0.2). Mediator is
  registered `Scoped`.
- ADR-0004 (as amended by ADR-0006): ports are defined in `Cotejo.Application` and implemented in
  infrastructure; `Cotejo.Data`, `Cotejo.Cache` and `Cotejo.Transport` may reference
  `Cotejo.Application` but never each other; composition happens only in `Cotejo.Api` through one
  extension method per layer.
- ADR-0005, implementation note of task #10: `AddNpgsqlDbContext` enables DbContext pooling and a
  retrying execution strategy, so explicit transactions (Outbox) must run inside
  `Database.CreateExecutionStrategy()`, and `CotejoDbContext` keeps a single
  `DbContextOptions<CotejoDbContext>` constructor without scoped services.
- Current code (verified in `src/`): `Cotejo.Data` holds an empty `CotejoDbContext` and `AddData()`
  (connection name `cotejo`); `Cotejo.Transport` registers a RabbitMQ `IConnection` through
  `AddTransport()` (AppHost resource `messaging`); `Cotejo.Api/Program.cs` calls
  `AddServiceDefaults()`, `AddData()`, `AddCache()`, `AddTransport()` and `AddApplication()`. No
  migration exists yet.

Out of scope: code, retry/dead-letter numbers (max attempts, backoff, polling interval, batch size)
and row-level security.

## Criteria

### Dispatching integration events to consumer handlers

| Option | Per-handler DI scope (own `DbContext`, own transaction) | Per-handler failure isolation and idempotency key | Fits ADR-0001 / ADR-0006 | Cost |
|---|---|---|---|---|
| Mediator `INotification` (integration events implement it, handlers are `INotificationHandler<T>`) | No: `ForeachAwaitPublisher` runs all handlers in one scope, so they share one `DbContext` and one transaction | No: all handlers write through the same `DbContext` and transaction, so one failure rolls back the others' work, and the `AggregateException` arrives only at the end; there is no stable identity per handler to key an idempotency record | Integration-event records in `IntegrationEvents` would depend on a library type | None to write; hard to change the publisher semantics |
| Own `IIntegrationEventHandler<T>` + dispatcher | Yes: the dispatcher creates one scope per handler | Yes: each handler has a stable consumer name; each runs and commits on its own | Events stay plain records implementing our own marker; Mediator keeps requests and in-module domain events | Small dispatcher, registry and DI scanning to write and test |
| Messaging framework (Wolverine, MassTransit, ...) | Yes | Yes | New library (needs its own ADR); ADR-0001 already rejected Wolverine for scope; it would decide the outbox, transports and hosting | Licence/maintenance review; large surface across Data, Transport and Api |

### Relay (moving outbox rows to handlers)

| Option | New infrastructure | Delivery | Replaceable later |
|---|---|---|---|
| PostgreSQL as the queue: a relay polls `messaging` with `FOR UPDATE SKIP LOCKED` and calls the dispatcher in-process | None: PostgreSQL is already there | At-least-once | Yes, behind `IOutboxRelay` |
| Relay publishes to RabbitMQ (`Cotejo.Transport`), consumers subscribe | Exchanges, queues, bindings, consumer hosting, broker-side retries | At-least-once (twice over: relay to broker, broker to consumer) | Yes |

### Claiming rows across concurrent relays

| Option | Exactly-once claiming | Extra columns / clean-up | Cost |
|---|---|---|---|
| Hold the claim transaction while dispatching the batch (`FOR UPDATE SKIP LOCKED`) | Yes, while the transaction lives; a crash releases the locks automatically | None | One long-ish transaction and one extra connection per running relay |
| Lease column (`locked_until`, `locked_by`), short claim transaction, dispatch outside it | Only as long as the lease is longer than the dispatch; an expired lease lets a second relay pick the row while the first is still running | Lease columns, lease length tuning, stuck-lease recovery | More moving parts and more timing assumptions |

### Domain event to integration event conversion

| Option | Explicit contract | Atomic with the business change | Leaks Domain types |
|---|---|---|---|
| Explicit: an Application handler maps the domain event and enqueues the integration event | Yes | Yes, when enqueued before the single `SaveChanges` | No |
| Automatic at `SaveChanges` (interceptor serialises every domain event to the outbox) | No: every domain event silently becomes public | Yes | Yes: domain events become wire contracts, against ADR-0006 section 3 |

## Decision

**Decision (accepted): PostgreSQL is the queue in v1. Integration events are dispatched by our own
`IIntegrationEventHandler<T>` dispatcher, one DI scope per handler, fed by a `PostgresOutboxRelay`
that claims rows with `FOR UPDATE SKIP LOCKED` and holds the claim transaction during dispatch.
Delivery is at-least-once; consumers are idempotent.**

### 1. Port placement

All messaging ports live in the shared kernel namespace **`Cotejo.Application.Abstractions.Messaging`**
(folder `src/Cotejo.Application/Abstractions/Messaging/`). Their PostgreSQL implementations live in
**`Cotejo.Data.Messaging`** (folder `src/Cotejo.Data/Messaging/`). Like the rest of the shared kernel
(ADR-0006 section 2), none of them references a module namespace.

| Type (`Cotejo.Application.Abstractions.Messaging`) | Role | Implemented in |
|---|---|---|
| `IIntegrationEvent` | Marker interface implemented by every record in `Cotejo.Application.<Module>.IntegrationEvents`. No members: message id, occurrence time and trace context are envelope data on the outbox row, not part of the event | n/a |
| `IIntegrationEventHandler<TEvent>` (`where TEvent : IIntegrationEvent`) | Consumer handler, lives in the consumer module `Cotejo.Application.<Consumer>`; declares a stable consumer name (section 2) | Consumer modules |
| Outbox port (e.g. `IOutbox`, `Enqueue(IIntegrationEvent)`) | Adds an outbox row to the current unit of work; it is written by the same `SaveChanges`, in the same transaction, as the business change. It does not open a connection or commit | `Cotejo.Data.Messaging` (`EfCoreOutbox` or similar, on the scoped `CotejoDbContext`) |
| Event-type registry (e.g. `IIntegrationEventTypeRegistry`) | Maps event name (section 8) to CLR type and back, and owns the `System.Text.Json` options used for payloads. Built once at startup by scanning the `Cotejo.Application` assembly; startup fails on a missing or duplicated name | `Cotejo.Application.Abstractions.Messaging` (plain .NET, no infrastructure) |
| Dispatcher (e.g. `IIntegrationEventDispatcher`, `DispatchAsync(envelope, ct)`) | Deserialises an envelope (id, name, payload, occurred-at, trace context) through the registry and runs every registered handler for that type (section 2) | `Cotejo.Application.Abstractions.Messaging` |
| `IOutboxRelay` | Claims and dispatches one batch of pending outbox rows (section 3) | `Cotejo.Data.Messaging` (`PostgresOutboxRelay`) |
| Consumer idempotency port (e.g. `IProcessedMessageStore`, `TryMarkProcessedAsync(messageId, consumer, ct)`) | Records that a consumer processed a message, inside the handler's transaction (section 4) | `Cotejo.Data.Messaging` |

The names marked "e.g." are indicative; the implementing task may adjust member names and
signatures, not placement or responsibility. The dispatcher runs each handler inside a transaction
through the unit-of-work port of ADR-0006 section 6 (cross-cutting, also in
`Cotejo.Application.Abstractions`), whose Data implementation wraps
`Database.CreateExecutionStrategy()` (ADR-0005 note of task #10).

A consumer handler may send a Mediator command of its own module, which passes through the
transaction/Outbox pipeline behaviour of ADR-0001. **That behaviour joins an ambient transaction
when one exists**: if the scoped unit of work already has an open transaction (the dispatcher's), the
behaviour does not begin, commit or roll back a transaction and does not open its own execution
strategy; it publishes the collected domain events and flushes with `SaveChanges` inside the ambient
transaction, and the owner of the transaction (the dispatcher) commits once, together with the
idempotency row. Only when no transaction is open (e.g. a request from the Api) does the behaviour
start and commit its own. Nested transactions and double commits are therefore impossible, and
consumer handlers do not bypass the pipeline.

Because a joined behaviour cannot roll back on its own, a consumer handler that receives a failed
`Result` from a joined command must turn it into a handler failure. The dispatcher then rolls back the
shared transaction, idempotency row included, and the message is redelivered; a failed command never
commits partial changes or marks the message as processed.

`Cotejo.Data` gains a `ProjectReference` to `Cotejo.Application`, which the ADR-0004 amendment
already allows.

### 2. Dispatcher

- **Our own `IIntegrationEventHandler<T>` and dispatcher, not Mediator `INotification`.** Integration
  events do not implement any Mediator type.
- **One DI scope per handler.** For each handler registered for the event type, the dispatcher
  creates a new `IServiceScope`, resolves the handler there, and runs it inside its own transaction
  (own `CotejoDbContext` instance from the pool). Handlers never share a `DbContext`, a transaction
  or a change tracker.
- **Stable per-handler consumer name.** Every handler declares its consumer name explicitly, in the
  form `<consumer-module>.<handler-kebab>` (e.g. `reconciliation.import-charge`). It is never derived
  from the CLR type name, so renaming or moving the class does not change it. Startup fails if a
  handler has no name or two handlers share one. Changing a consumer name makes every past message
  look new to that consumer; it is treated as a new consumer.
- Handlers run sequentially within a message (no parallel fan-out in v1). A failing handler does not
  stop the others: the dispatcher runs the rest, then reports the message as failed (section 4).
- Handlers are registered by scanning the `Cotejo.Application` assembly in `AddApplication()`
  (reflection at startup; no source generator).
- **Mediator stays** for commands, queries and pipeline behaviours, and for in-module domain events
  (`IDomainEvent` adapted to a Mediator notification, ADR-0001 and ADR-0006 section 5). The two
  mechanisms do not overlap: a Mediator notification handler only handles its own module's domain
  events; an `IIntegrationEventHandler<T>` only handles another module's integration events, along an
  ADR-0006 matrix edge. A module does not handle its own integration events.

### 3. Relay

- `IOutboxRelay` is defined in `Cotejo.Application.Abstractions.Messaging`.
- `PostgresOutboxRelay` (implementation) and `OutboxRelayHostedService` (a `BackgroundService` that
  calls `IOutboxRelay` in a loop) live in `Cotejo.Data.Messaging`.
- `Cotejo.Data` exposes one extension, `AddOutboxRelay()` (`IHostApplicationBuilder`, next to
  `AddData()`), which registers the hosted service **only when `Outbox:Relay:Enabled` is `true`**.
  A missing key means `false`. The Api calls it once in `Program.cs` and sets
  `"Outbox": { "Relay": { "Enabled": true } }` in `appsettings.json`. Integration tests may disable it
  and call `IOutboxRelay` directly for deterministic tests. The outbox port, registry, dispatcher and
  idempotency store are registered by `AddData()` / `AddApplication()` regardless of the flag, so
  producers can always enqueue.
- Several Api instances may run the relay at the same time; `SKIP LOCKED` (section 5) keeps them
  from claiming the same rows.
- **`Cotejo.Transport` / RabbitMQ is not used for module events in v1.** A later broker relay
  implements the same `IOutboxRelay` (claim rows, publish to the broker, mark processed) together
  with a broker consumer that calls the same dispatcher; handlers, consumer names, event names and
  the idempotency guard do not change. How that relay reads the outbox while `Data` and `Transport`
  may not reference each other is for the broker ADR to decide.

Implementation note (task #34, deviates from this section on one point): `appsettings.json` of the Api
sets `"Outbox": { "Relay": { "Enabled": false } }`, **not** `true`, until the migration strategy for
non-Development environments is in place (`ApplyCotejoMigrationsAsync`, section 9, added by task #55, covers Development only);
turning it on is a later, explicit change. The Api integration-test factory sets the flag to `false`
explicitly. `AddOutboxRelay()` reads the flag once, at registration, and registers
`OutboxRelayHostedService` with `TryAddEnumerable` (calling it twice adds one). The settings live in
`OutboxRelayOptions` (`Outbox:Relay`): `Enabled` (default `false`) and `PollingInterval` (default 1 s,
validated positive by `AddData()`). The service ticks on a `PeriodicTimer` (driven by the injected
`TimeProvider`), first tick at start; each tick creates its own DI scope, resolves `IOutboxRelay` from
it and claims batches until one is not full; a failing tick is logged and the next one runs; stopping
the host cancels the running batch without an error. Tracing: every dispatch starts an activity of the
`ActivitySource` `Cotejo.Outbox` (`OutboxTelemetry`, kind Consumer, name `process <event type>`,
`messaging.*` tags), parented by `ActivityContext.TryParse(traceparent)`; a null or invalid
`traceparent` starts a root activity, never a child of the relay's ambient activity. Handlers run
inside it, so their spans (and the `traceparent` of events they enqueue) continue the producer's trace.
ServiceDefaults adds the sources by wildcard (`AddSource("Cotejo.*")`), so it still references no Cotejo
project (ADR-0004). The relay logs `EventId`, `EventType` and `ConsumerName` as structured values (a
log scope per message plus one entry per handled or failed consumer).

### 4. Delivery semantics

- **At-least-once.** A message may be delivered to a handler more than once: after a handler
  failure, a relay crash, a transient-failure retry of the execution strategy, or a crash between a
  handler's commit and the `processed_at` update.
- **No ordering guarantee across messages.** The relay reads with `ORDER BY id` on UUID v7 ids,
  which is roughly creation order only (ids are generated by application instances whose clocks
  differ, concurrent transactions commit in a different order, `SKIP LOCKED` skips rows held by
  another relay, and a failed message is retried after later ones succeed). **No consumer may depend
  on order.** Consumers that need it compare a version or timestamp carried in the event (e.g. fee
  schedule version and validity period, ADR-0006 section 8) and ignore stale data.
- **Handlers must be idempotent.** The dispatcher enforces it for database effects with a guard
  that runs inside each handler's transaction, **before the handler body**:
  - The idempotency port executes a raw SQL statement
    `INSERT INTO messaging.processed_messages (message_id, consumer, processed_at) VALUES (...)
    ON CONFLICT (message_id, consumer) DO NOTHING` and checks the number of affected rows.
  - **1 row**: first delivery to this consumer; the handler runs and its changes commit together
    with the guard row. If the handler fails, the transaction rolls back and the guard row with it.
  - **0 rows**: already processed (or being processed, see below); the handler is skipped and the
    transaction commits with no changes.
  - The guard is **not** a tracked EF entity (a duplicate would only surface at `SaveChanges`, after
    the handler's side effects), does **not** rely on catching a unique violation (`23505` aborts
    the PostgreSQL transaction, so nothing else can run in it), and is **not** a `SELECT` followed
    by an `INSERT` (two deliveries can both see "absent" and both run the handler).
  - Under Read Committed (the PostgreSQL default, which the transaction uses), a concurrent
    duplicate delivery to the same consumer blocks on the conflicting insert until the first
    transaction ends: if the first commits, the insert affects 0 rows and the duplicate is skipped;
    if it rolls back, the insert succeeds and the duplicate runs the handler.

  Effects outside PostgreSQL (HTTP calls, files, cache) are not covered by the guard; such handlers
  must be idempotent by themselves (e.g. idempotency keys).
- **A failure in one handler causes redelivery to all handlers of that message.** The message stays
  pending (`processed_at` null, attempt count and last error updated) and the whole envelope is
  dispatched again later. Handlers that already succeeded are skipped by their idempotency row; only
  the failed ones do work again.
- Retry limits, backoff and dead-lettering are out of scope here (a follow-up task); until then a
  permanently failing message is retried on every poll.

  Implementation note (task #33, does not change the decision): on a failed delivery
  `PostgresOutboxRelay` sets `attempts = attempts + 1`, `last_error` (per failed handler: consumer
  name, then exception type and message or error code and message; NUL and lone UTF-16 surrogates,
  which PostgreSQL `text` rejects, replaced with U+FFFD so the write cannot abort the claim
  transaction; truncated to 2000 characters without splitting a surrogate pair) and
  `next_attempt_at = now + OutboxRetryBackoff.Delay(attempts)`, leaving `processed_at` null. The
  backoff is the pure `OutboxRetryBackoff` (`Cotejo.Application.Abstractions.Messaging`):
  `BaseRetryDelay * 2^(attempts - 1)` capped at `MaxRetryDelay`, no jitter. When the new count reaches
  `MaxAttempts`, `dead_at = now` instead, and the claim query (`dead_at IS NULL`) never picks the row
  again. An unknown type or an undeserializable payload is dead-lettered on the first attempt. "Now" is
  the injected `TimeProvider` (the clock that also stamps `processed_at`); the claim compares
  `next_attempt_at` with the database's `now()`. Settings live in `OutboxRelayOptions`
  (`Outbox:Relay`): `MaxAttempts` (default 10), `BaseRetryDelay` (default 5 s), `MaxRetryDelay`
  (default 15 min), validated by `AddData()`. Replaying dead messages is a follow-up.

### 5. Claim strategy

`PostgresOutboxRelay` processes one batch per call, in a scope of its own:

1. `db.Database.CreateExecutionStrategy().ExecuteAsync(...)` wraps steps 2-5 (ADR-0005 note of
   task #10); a transient failure re-runs the whole batch, which section 4 already tolerates.
2. Begin a transaction on the relay's `CotejoDbContext`.
3. Claim: `SELECT ... FROM messaging.outbox_messages WHERE processed_at IS NULL ORDER BY id
   LIMIT @batch FOR UPDATE SKIP LOCKED`.
4. For each claimed row, call the dispatcher. Handlers run in their own scopes, connections and
   transactions (section 2), not in the claim transaction. On success set `processed_at = now()`; on
   failure increment the attempt count and store the last error.
5. Commit the claim transaction, releasing the row locks.

**The claim transaction is held during dispatch; there is no lease column.** While it is open, the
row locks guarantee that no other relay claims the same rows, so claiming is exactly-once across
relays. If the relay process dies, PostgreSQL rolls back and releases the locks, and the rows become
claimable again: no lease expiry, no stuck-lease recovery. Because handlers commit separately, a crash
after a handler commits and before step 5 leaves `processed_at` null and the message is redelivered;
the idempotency guard (section 4) absorbs it.

Consequences of holding the transaction: batches stay small and handlers short; each running relay
uses one connection for the claim plus one per running handler (connection pool sizing must allow
for it); PostgreSQL `idle_in_transaction_session_timeout`, if set, must exceed the longest batch.
A long-held claim transaction also holds back the database's xmin horizon: while it is open, vacuum
cannot remove row versions that became dead after it started, in any table of the database. High-churn
tables such as `outbox_messages` (every row is inserted, then updated) and `processed_messages` bloat
and their queries slow down. This is another reason for small batches and short handlers.

### 6. Tables in schema `messaging`

Both tables live in the PostgreSQL schema **`messaging`** (ADR-0006 section 7), configured in
`Cotejo.Data.Messaging` and part of the single `CotejoDbContext` and its migrations history.

- **Outbox** (e.g. `messaging.outbox_messages`): `id` (uuid, UUID v7 generated in the application,
  primary key, also the message id), `type` (event name, section 8), `payload` (`jsonb`),
  `occurred_at` (`timestamptz`), `trace_parent` (W3C trace context, nullable, to continue the
  OpenTelemetry trace in the relay), `processed_at` (`timestamptz`, nullable), `attempts` (int),
  `last_error` (text, nullable). A partial index on `id` where `processed_at IS NULL` serves the
  claim query.

  Implementation note (task #28, does not change the decision): the column list above is
  indicative. The shape actually created by the first migration is the one of task #28
  (`OutboxMessageConfiguration` in `Cotejo.Data.Messaging`): `id`, `tenant_id`, `aggregate_type`,
  `aggregate_id`, `type`, `payload` (`jsonb`), `traceparent`, `created_at`, `processed_at`,
  `attempts` (default `0`), `next_attempt_at` (not null, default `now()`), `last_error`, `dead_at`,
  with the partial index `ix_outbox_messages_next_attempt_at` on `(next_attempt_at)` where
  `processed_at IS NULL AND dead_at IS NULL`. The relay task adapts the claim query of section 5
  accordingly.
- **Consumer idempotency** (e.g. `messaging.processed_messages`): `message_id` (uuid), `consumer`
  (text, the stable consumer name), `processed_at` (`timestamptz`); primary key
  `(message_id, consumer)`. No foreign key to the outbox, so outbox rows can be cleaned up
  independently.

The idempotency table is not called "inbox", to avoid confusion with the Ingestion module's
`InboxMessage` aggregate (webhooks/files). The PostgreSQL schema `messaging` is unrelated to the
AppHost RabbitMQ resource of the same name. Retention and clean-up of processed rows are out of scope
here (follow-up).

Implementation note (task #32, does not change the decision; final names for sections 1, 4 and 6):

- The consumer idempotency port is `IConsumerExecution`
  (`Cotejo.Application.Abstractions.Messaging`), with
  `RunOnceAsync(consumerName, eventId, Func<CancellationToken, ValueTask<Result>> handle, ct)`. Its
  implementation is `EfCoreConsumerExecution` (`Cotejo.Data.Messaging`), registered scoped by
  `AddData()`. The dispatcher resolves it in each handler's own scope and passes the handler's stable
  `ConsumerName` and the event's `EventId`; a handler never runs without it.
- The guard owns the handler's transaction (instead of a separate unit-of-work port wrapping it): inside
  `Database.CreateExecutionStrategy()` it begins a transaction on the scoped `CotejoDbContext`, **claims
  the key first** with `INSERT INTO messaging.processed_integration_events (consumer_name, event_id,
  processed_at) ... ON CONFLICT (consumer_name, event_id) DO NOTHING`, skips the handler (success) when no
  row was inserted, otherwise runs the handler, saves its pending changes and commits them with the key. A
  failed `Result` or an exception rolls back everything, key included.
- The table is `messaging.processed_integration_events (consumer_name text, event_id uuid, processed_at
  timestamptz not null)`, primary key `pk_processed_integration_events (consumer_name, event_id)`, no
  foreign key (`ProcessedIntegrationEventConfiguration`, migration `CreateProcessedIntegrationEvents`).
  The indicative names of sections 1, 4 and 6 (`IProcessedMessageStore`, `messaging.processed_messages
  (message_id, consumer)`) are not used.
- The guard covers only side effects written through the handler's scoped `CotejoDbContext`.

### 7. Domain event to integration event conversion is explicit

There is no automatic conversion at `SaveChanges` (no interceptor serialising domain events into the
outbox). The producer module converts explicitly in `Cotejo.Application.<Producer>`:

- An aggregate raises a domain event (`IDomainEvent`, `Cotejo.Domain.<Producer>`).
- An in-module Mediator notification handler (or the command handler itself) maps it to a record in
  `Cotejo.Application.<Producer>.IntegrationEvents` and calls the outbox port.
- This happens **before** the unit of work's single `SaveChanges`, so the business change and the
  outbox row commit in one transaction. The transaction/Outbox pipeline behaviour (ADR-0001
  Consequences) is where domain events collected from the unit of work are published before the
  commit; how it collects them is decided by that behaviour's task. When it runs inside a consumer
  handler, it joins the dispatcher's ambient transaction instead of opening its own (section 1).

Not every domain event becomes an integration event; only those a module chooses to publish.

### 8. Event naming and versioning

- Every integration event has a name **`<module>.<event-kebab>.v<N>`**, where `<module>` is the
  lower-case module name (the same as its schema: `tenancy`, `contracts`, `ingestion`, `ledger`,
  `reconciliation`, `closing`, `insights`, `audit`), `<event-kebab>` is the event in kebab-case, past
  tense, and `<N>` starts at 1. Examples: `ledger.charge-recorded.v1`,
  `contracts.fee-schedule-version-published.v1`.
- The name is declared explicitly on the record (e.g. an attribute) and stored in the outbox `type`
  column. It is never derived from the CLR type or namespace, so refactoring code does not change it.
- **A breaking change gets a new type and a new name**: e.g. `ChargeRecordedV2` with
  `ledger.charge-recorded.v2`. Breaking means removing, renaming or retyping a member, or changing its
  meaning. Adding an optional member that old consumers can ignore is not breaking and keeps the name.
  During a transition the producer enqueues both versions; the old one is removed only when no
  consumer handles it and no pending outbox row carries it.

### 9. Migration application strategy

- Migrations for the single `CotejoDbContext` live in `Cotejo.Data` (one history, ADR-0006
  section 7); the folder layout is left to the first task that adds a migration.
- **Design-time tooling**: `CotejoDbContext` is registered only through the Aspire
  `AddNpgsqlDbContext` call in `AddData()`, which runs inside the Api host and needs the
  AppHost-injected connection string, so `dotnet ef` cannot build it from the Api. `Cotejo.Data`
  therefore gets an `IDesignTimeDbContextFactory<CotejoDbContext>` (namespace `Cotejo.Data`) that
  builds `DbContextOptions<CotejoDbContext>` with `UseNpgsql` and calls the single options
  constructor (consistent with the ADR-0005 note of task #10). It reads the connection string from
  the `ConnectionStrings__cotejo` environment variable when set, and otherwise uses a local
  placeholder (no secret committed): adding a migration or building a bundle does not need a live
  database. `dotnet ef` commands use `Cotejo.Data` as both project and startup project.
- **New package reference (recorded against ADR-0005)**: `Microsoft.EntityFrameworkCore.Design`
  (MIT, part of EF Core, which the stack already lists), referenced **only** by `Cotejo.Data` with
  `PrivateAssets="all"` so it never flows to `Cotejo.Api` or to test projects; pinned centrally on
  the same 10.0.x line as `Npgsql.EntityFrameworkCore.PostgreSQL` 10.0.4. The exact version is
  **to verify** on nuget.org by the first migration task, which also adds an implementation note to
  ADR-0005. `Microsoft.EntityFrameworkCore.Tools` is not needed; the `dotnet-ef` global/local tool is
  used instead.
- **Applying migrations at startup**: `Cotejo.Data` exposes one extension,
  `ApplyCotejoMigrationsAsync(this IHost host)`, next to `AddData()` and `AddOutboxRelay()`. It runs
  `CotejoMigrations.MigrateCotejoDatabaseAsync` (advisory lock, see below) inside `Database.CreateExecutionStrategy()` in a scope of its own, and
  does so **only when both** `Database:MigrateOnStartup` is `true` **and** the host environment is
  Development (`IHostEnvironment.IsDevelopment()`); otherwise it does nothing. A missing key means
  `false`. `Program.cs` calls `await app.ApplyCotejoMigrationsAsync();` after `builder.Build()` and
  before `app.Run()` (so before the relay hosted service starts); it never calls
  `Database.MigrateAsync()` itself (ADR-0004 rule 4: composition only through layer extensions).
- **Development (Aspire AppHost) and integration tests**: `appsettings.Development.json` sets
  `Database:MigrateOnStartup` to `true`. The Api integration-test factory already runs the Api in
  Development (ADR-0005 note of task #14), so it gets migrations the same way. Data integration
  tests that do not host the Api call `MigrateAsync()` in their fixture.
- **Other environments**: migrations are applied by a deployment step before the new Api version
  starts, using an EF Core migration bundle (`dotnet ef migrations bundle`) or an idempotent SQL
  script generated from the same migrations. The environment check means the Api never migrates
  outside Development, even if `Database:MigrateOnStartup` is set by mistake.
- EF Core 9+ takes a database-wide lock while migrating, so two Api instances starting together in
  Development do not apply migrations twice (Npgsql provider support **to verify** by the first
  migration task).
- A separate migration worker project (the Aspire "migration service" pattern) is not used: it would
  add a project to the configured layout.

Implementation note (task #28, does not change the decision): migrations live in
`src/Cotejo.Data/Migrations/` (namespace `Cotejo.Data.Migrations`); the migrations history table is
`messaging."__EFMigrationsHistory"`; the design-time factory is `CotejoDesignTimeDbContextFactory`;
the Design package version and the Npgsql migration lock are verified and recorded in the ADR-0005
implementation note of task #28.

Implementation note (task #32, corrects the migration-lock bullet above): the EF Core lock does **not**
keep two instances from applying the same migration with the Npgsql provider. Its
`LOCK TABLE messaging."__EFMigrationsHistory"` is released when each migration's transaction commits, so
with two or more pending migrations a second instance applies a migration the first one is still
applying. Concurrent runs are serialized by a PostgreSQL session advisory lock taken by
`CotejoMigrations.MigrateCotejoDatabaseAsync(this DatabaseFacade, CancellationToken)` in `Cotejo.Data`
(see the ADR-0005 note). `ApplyCotejoMigrationsAsync` must call it instead of `Database.MigrateAsync()`
(added by task #55, in `DependencyInjection`). Migration bundles and SQL scripts do not take the advisory
lock; the deployment step must not run them concurrently.

Amendment (Development seed data, task #56). `ApplyCotejoMigrationsAsync` also seeds Development data after
a successful `MigrateCotejoDatabaseAsync`. It seeds only when the host environment is Development,
`Database:MigrateOnStartup` is `true` and `Database:SeedOnStartup` is `true` (a missing key means `false`).
`appsettings.Development.json` sets both; the Api integration-test factory sets `SeedOnStartup` to `false`
explicitly.

Seeding goes through the internal seam `IDevelopmentSeeder` in `Cotejo.Data.Seeding`, which references no
module namespace. All registered seeders run, each in its own transaction inside
`Database.CreateExecutionStrategy()`, inserting fixed-id rows with `INSERT ... ON CONFLICT DO NOTHING`.
Re-runs and concurrent instances are therefore no-ops, and the advisory lock isn't needed.

The technical seeder lives in `Cotejo.Data.Messaging`. It writes outbox rows (processed, dead-lettered, and
pending with a far-future `next_attempt_at`) with `devseed.*` event types unknown to the registry, and
`processed_integration_events` rows with `devseed.*` consumer names. A seeded row can never be claimed or
dispatched, and can never suppress a real delivery.

Module seeders live in `Cotejo.Data.<Module>` and are registered by that module's `Add<Module>Data()`. Each
writes only its own schema, event names and consumer names, and never adds due-pending outbox rows.

Rejected:

- EF `HasData`: the seed data would reach every environment through migrations.
- EF `UseSeeding`/`UseAsyncSeeding`: these fire on every migrate call, including in test fixtures.
- A seed CLI or a worker project: this changes the layout (ADR-0008 §9).

Amendment (tenant context, ADR-0012). The event remains the source of `TenantId` (`evt.TenantId` is copied to
`tenant_id`). `OutboxWriter` rejects an event whose `TenantId` differs from the scope's `ITenantContext`
(`InvalidOperationException`); with no tenant context it accepts the event only for a `Platform` actor or inside
a system scope. The dispatcher calls `ITenantContextSetter.Set(evt.TenantId)` in each handler's scope, before
the handler is resolved (section 2). The outbox and `processed_integration_events` are system relay tables and
are not tenant-filtered. A pooled `CotejoDbContext` receives the tenant through a scoped lease wrapper, never
through its constructor, so pooling and the retrying execution strategy of ADR-0005 stay.

## Alternatives considered

- **Mediator notifications for integration events**: no code to write, but `ForeachAwaitPublisher`
  runs all handlers in one scope (shared `DbContext` and transaction, so one handler's failure rolls
  back the others' work and the idempotency row cannot be per consumer); it runs every handler and
  throws an `AggregateException` at the end, so the caller learns only afterwards which handlers
  failed, with no stable per-handler identity to record or retry them separately. A custom
  `INotificationPublisher` could create scopes, but not that identity. Rejected.
- **Wolverine / MassTransit**: complete outbox, relay and consumer stack, but a new framework that
  would decide the design of Data, Transport and Api; would need its own library ADR. Rejected for v1.
- **RabbitMQ (`Cotejo.Transport`) in v1**: more infrastructure (topology, consumer hosting, broker
  retries) with no capability we need now; a single-process monolith gains nothing from a broker
  hop. Kept as the replacement path behind `IOutboxRelay`.
- **Lease column instead of holding the claim transaction**: shorter transactions, but exactly-once
  claiming then depends on lease length versus dispatch time, and needs stuck-lease recovery.
  Rejected.
- **Dispatching inside the claim transaction** (handlers share the relay's connection): handler
  effects and `processed_at` would commit atomically, but one handler failure would roll back the
  whole batch, and handlers would have to use the relay's connection instead of their own scope.
  Rejected.
- **Automatic domain-to-integration conversion at `SaveChanges`**: no mapping code, but every domain
  event becomes a public contract carrying Domain types. Rejected (ADR-0006 section 3).
- **Event names from CLR type names** (`AssemblyQualifiedName` or full name): no attribute needed,
  but a rename or a namespace move breaks pending rows and consumers. Rejected.
- **Migrations: Api always migrates at startup** (every environment): simplest, but gives the
  application DDL rights in production and couples a rollout to schema changes. Rejected.
  **Separate migration worker project**: the Aspire-recommended shape, but changes the configured
  layout. Rejected for now. **Deferring the decision**: the first outbox task needs the `messaging`
  tables in development and tests, so it would have to decide anyway.

## Consequences

- New code (follow-up tasks): the messaging ports, registry and dispatcher in
  `Cotejo.Application.Abstractions.Messaging`; `EfCoreOutbox`, `PostgresOutboxRelay`,
  `OutboxRelayHostedService`, the idempotency store and the two entity configurations in
  `Cotejo.Data.Messaging`; `AddOutboxRelay()`; the first migration, the design-time
  `IDesignTimeDbContextFactory<CotejoDbContext>` and `ApplyCotejoMigrationsAsync()` in `Cotejo.Data`;
  the `Outbox:Relay:Enabled` and `Database:MigrateOnStartup` settings in the Api.
- The transaction/Outbox pipeline behaviour (ADR-0001) must detect an ambient transaction and join
  it (section 1); its task tests both paths (Api request and consumer handler).
- `Cotejo.Data` gains a `PrivateAssets="all"` reference to `Microsoft.EntityFrameworkCore.Design`
  (section 9); QA rejects it anywhere else.
- `Cotejo.Data` references `Cotejo.Application` (allowed by the ADR-0004 amendment).
- Every integration-event record declares a name following section 8; every consumer handler
  declares a consumer name following section 2. Startup fails otherwise.
- Every consumer must tolerate duplicates and any order. QA rejects a handler that assumes order or
  has non-database side effects without its own idempotency.
- Architecture tests (ADR-0007) should add: `IIntegrationEventHandler<T>` implementations live in
  `Cotejo.Application.<Module>` and handle only events of producers allowed by the ADR-0006 matrix;
  integration-event records live only in `Cotejo.Application.<Module>.IntegrationEvents` and
  implement no Mediator type; `Cotejo.Application.Abstractions.Messaging` references no module.
- A long-running or slow handler holds the claim transaction and delays the whole batch; handlers
  that need real work should record it and do it later, outside the dispatch.
- Cross-module data stays eventually consistent; latency is bounded by the relay polling interval
  (value decided by the implementing task).
- Replacing PostgreSQL with a broker later touches the relay and adds a consumer host; handlers,
  names and the idempotency guard stay as they are.

## Open questions

None. Resolved at acceptance (2026-12-04):

- The migration strategy of section 9 is accepted (Api migrates at startup through
  `ApplyCotejoMigrationsAsync()` only in Development with `Database:MigrateOnStartup`; bundle or
  idempotent script elsewhere; design-time factory and `Microsoft.EntityFrameworkCore.Design` in
  `Cotejo.Data`).
- The transaction/Outbox pipeline behaviour joins an ambient transaction (section 1); consumer
  handlers do not bypass the transactional pipeline, and a failed `Result` from a joined command fails
  the handler.
- The idempotency guard is enforced by the dispatcher (database effects), not left entirely to each
  handler.

Deferred to follow-up tasks (not blocking acceptance):

- Retry limits, backoff, dead-letter handling, polling interval and batch size.
- Retention and clean-up of processed outbox and idempotency rows.
- Replay/backfill for a new consumer that must build a projection from past events (ADR-0006
  Consequences). Until it is decided, a consumer added after events were processed sees only new
  events; its projection must be seeded another way (e.g. a one-off backfill task).
- Row-level security. (Tenant context on messages is decided in ADR-0012.)
