# 0012. Tenant context and data isolation

- Status: Accepted
- Date: 2026-12-07
- Deciders: João Carlos de Castro Oliveira
- Accepted on: 2026-12-07 by João Carlos de Castro Oliveira
- Amends: ADR-0008 (tenant on messages; recorded there as "Amendment (tenant context, ADR-0012)")

## Context

ADR-0011 fixes the token contract: a valid token carries one `tenant_id` and one `principal_type`, and the
Api never takes the caller's tenant from the request. ADR-0011 section 10 left the inside of the application
to this ADR: how the tenant reaches handlers, how it reaches integration-event handlers, and how EF Core
keeps one tenant from reading or writing another's rows. ADR-0013 (credential endpoints) and the
forthcoming ADR on tenant onboarding and the platform principal (number 0014 reserved, in preparation) depend
on it. Because that ADR does not exist yet, this one states the rules it needs itself (section 1, "Platform
actor"): a principal that acts for Cotejo, not for a tenant, and therefore has an actor but no tenant.

What exists today (verified in `src/`):

- `IIntegrationEvent.TenantId` (`Cotejo.Application.Abstractions.Messaging`) is the only tenant type in
  Application. `OutboxWriter` (scoped, `Cotejo.Data.Messaging`) copies `evt.TenantId` into
  `messaging.outbox_messages.tenant_id`, without checking it against anything.
- `IntegrationEventDispatcher` (singleton, Application) creates one `IServiceScope` per handler
  (ADR-0008 section 2). Nothing is put in that scope before the handler is resolved.
- `CotejoDbContext` is `sealed`, has one `DbContextOptions<CotejoDbContext>` constructor and an
  `OnModelCreating` that applies the configurations of its assembly. `AddData()` registers it with
  `AddNpgsqlDbContext`, which enables **DbContext pooling** and a **retrying execution strategy**.
  ADR-0005 (note of task #10) forbids scoped services in the constructor: a pooled instance is built once
  and reused by many scopes, so a constructor-injected service would belong to the first scope forever.
- `Cotejo.Domain.Abstractions` holds `AggregateRoot`, `EntityId` and `IDomainEvent`. No entity is tenant-owned
  yet; the outbox table has a `tenant_id` column but is system infrastructure.
- ADR-0010 section 10 classifies tenant ids as Financial (never in logs, scopes, tags or ProblemDetails) and
  `sub` as Personal.

Facts from the issue and its answers: the guard is built now; ADR-0011 is Accepted; the later
active-`Tenant` check (issue #136) must plug in without touching handlers; Keycloak calls must stay outside
database transactions; API credentials live in Keycloak (ADR-0013), not in a tenant table.

Out of scope: code (follow-up tasks), PostgreSQL row-level security, per-tenant databases or schemas.

## Criteria

### Where the tenant lives while a request or message is handled

| Option | Works with a pooled `CotejoDbContext` | Same mechanism for Api and relay | Fails closed | Cost |
|---|---|---|---|---|
| Argument on every handler, repository and query | Yes | Yes | No: forgetting it is a compile-time success and a data leak | Noisy; every signature changes |
| `AsyncLocal` / ambient static | Yes | Yes | Weakly | Hidden state, leaks across scopes and tests |
| **Scoped holder (`ITenantContext`), filled once per DI scope** | Yes, if the context reads it at lease time (below) | Yes: the Api scope and each handler scope are DI scopes | Yes: reading an unset holder throws | Small holder and two fillers |
| Constructor injection of the holder into `CotejoDbContext` | **No**: pooled instance is shared by scopes (ADR-0005) | n/a | n/a | Would force dropping pooling |

### How the pooled context learns the tenant

| Option | Keeps pooling | Keeps the retrying execution strategy | Query filters see the current tenant |
|---|---|---|---|
| Drop pooling (`AddDbContext`) and inject the holder | No | Yes | Yes |
| `IDbContextFactory<CotejoDbContext>` created per call with the tenant | Yes (pooled factory) | Yes | Yes, but every caller changes and the factory is easy to bypass |
| **Scoped wrapper binds the tenant on lease; the context exposes a bound-tenant member read by the filters** | Yes | Yes | Yes |
| `DbConnection` interceptor reading `AsyncLocal` | Yes | Yes | Only in SQL, not in EF filters |

### How a query is scoped to a tenant

| Option | Opt-in per query | Applies to joins and `Include` | Escape hatch is visible |
|---|---|---|---|
| Hand-written `Where(e => e.TenantId == ...)` | Yes (forgettable) | No | n/a |
| Unnamed global query filter | No | Yes | `IgnoreQueryFilters()` drops **every** filter, soft-delete ones included |
| **Named query filter (EF Core 10)** on an `ITenantOwned` marker | No | Yes | `IgnoreQueryFilters(["tenant"])` drops only this filter, and is funnelled through one API |
| PostgreSQL row-level security | No | Yes | Role change |

## Decision

**A scoped `ITenantContext` is set once per DI scope: by the Api from the validated `tenant_id` claim and
by the integration-event dispatcher from `evt.TenantId`. Reading it while unset throws. The pooled
`CotejoDbContext` receives it when a scope leases the context, through a scoped wrapper, never through the
constructor. Tenant-owned entities (`ITenantOwned`) get a named EF Core 10 query filter, a save-time guard,
and a single explicit bypass API in `Cotejo.Data`. The outbox and the idempotency table are system tables and
are not filtered.** Row-level security is a possible later layer, not decided here.

### 1. `ITenantContext` and the actor

Both live in the new shared-kernel namespace **`Cotejo.Application.Abstractions.MultiTenancy`**
(folder `src/Cotejo.Application/Abstractions/MultiTenancy/`). They reference no module (ADR-0006 section 2)
and no infrastructure type.

| Type | Role |
|---|---|
| `ITenantContext` | Read-only. `Guid TenantId` returns the scope's tenant and **throws `InvalidOperationException` when the scope has none**. `bool TryGetTenantId(out Guid tenantId)` is the non-throwing probe, for infrastructure that must tell "no tenant" from "tenant" (the outbox writer, section 4; the context binding, section 5). Handlers use `TenantId` only |
| `ITenantContextSetter` | Write side, used only by the two fillers below and by tests: `Set(Guid tenantId)`. Registered scoped, resolving to the same holder instance as `ITenantContext` |
| `TenantContext` (holder, internal to the DI registration) | Scoped. `Set` accepts a non-empty GUID **once**; a second call, with any value, and `Guid.Empty` both throw. There is no `Clear` and no way to change the tenant of a scope |
| `ICurrentActor` | Read-only, next to `ITenantContext`: `ActorKind Kind` (`User`, `Service`, `Platform`), `string Subject` (the `sub` claim, **Personal**), `string? ClientId` (`azp`). Throws when unset, like the tenant. It is the source of the actor fields of audit events (ADR-0013 section 7). It is a separate accessor from the tenant, so a platform request has an actor and no tenant |

Rules:

- **Set once, fail closed.** A scope that reaches a handler without a tenant is a bug, not a default: reading
  throws. A platform request never has a tenant context; platform handlers depend on `ICurrentActor` only.
- **Fillers.** (a) The Api, in one authorization/middleware step after token validation (ADR-0011 section 9),
  reads the validated `tenant_id` (single GUID string, ADR-0011 section 2) and `principal_type`/`sub`/`azp`, and
  fills both holders. It never reads the tenant from the route, header, query or body. (b) The integration-event
  dispatcher, in each handler's scope **before the handler is resolved**, calls `Set(evt.TenantId)` and leaves
  `ICurrentActor` unset (a handler that needs the actor of the original command reads it from the event, as
  ADR-0013's events carry `ActorSubject`). The singleton dispatcher resolves `ITenantContextSetter` from that
  scope; it does not hold the tenant itself.
- **Tenant values are Financial** (ADR-0010 section 10): never in a log, log scope, span tag, metric tag or
  ProblemDetails. The holder has no `ToString` that prints the id, and `ICurrentActor.Subject` is only logged
  with `[Personal]`.
- Tests fill the holders directly through `ITenantContextSetter`.

#### Platform actor

`ActorKind.Platform` is reserved for a caller that acts for Cotejo itself (back-office systems, for example to
onboard a tenant), not for any tenant. It is the one case where a request legitimately has **no tenant**:

- A platform request has `ICurrentActor` (kind `Platform`) and **no** `ITenantContext` value. No fake or
  "system" tenant id is invented for it: a magic id would need a special case in every check, and a leaked
  platform token could then reach tenant data under that id.
- Platform handlers must not depend on `ITenantContext`; reading it throws, so tenant-scoped code cannot be
  reached by accident. A platform command that must touch tenant-owned data opens the named-tenant system scope
  of section 6 for one tenant.
- How a platform token is issued and validated (claims, roles, endpoints) is outside this ADR; it belongs to the
  tenant onboarding and platform principal ADR (0014 reserved, in preparation). This ADR only requires that the
  Api fills `ICurrentActor` with kind `Platform` for such a token and leaves `ITenantContext` unset.

#### Tenant resolution seam

The Api does not call `Set` from the claim directly. It goes through **one** port in
`Cotejo.Application.Abstractions.MultiTenancy`, **`ITenantResolver`**:
`ValueTask<Result<Guid>> ResolveAsync(Guid claimedTenantId, ActorKind kind, CancellationToken ct)`. The edge
step calls it once per request, then sets the context from the returned id. In v1 the only implementation
accepts any valid non-empty id (ADR-0011 section 7: until the `Tenancy` module mirrors tenants, the token is
enough). The later active-`Tenant` check (issue #136) is a new implementation of this port, with a cached
lookup, rejecting `Pending` and `Suspended` tenants and skipping platform tokens. Handlers, repositories and the
EF guard do not change when it lands.

*Update (issue #136):* the active-tenant check has landed as `ActiveTenantResolver`, which replaces the allow-any
implementation. Cache TTLs (30 s positive, 5 s negative, time-based per-instance invalidation) and the 503
fail-closed rule are in ADR-0014 section 11.

The seam covers requests only. **The dispatcher does not call it**: an integration event is a fact already
committed, and its consumers must still process it if the tenant has since been suspended.

### 2. Amendments to ADR-0008

1. **The event stays the source of `TenantId`.** `IIntegrationEvent.TenantId` is unchanged; the outbox
   `tenant_id` column keeps the value of `evt.TenantId`; no tenant is added to the envelope separately.
2. **`OutboxWriter` rejects a mismatch with the current tenant.** In `Enqueue`, before serialising
   (`OutboxWriter` already has the scoped `CotejoDbContext`; it additionally takes `ITenantContext`,
   `ICurrentActor` and the system-scope state, section 6, all scoped):
   - a tenant context is resolved: `evt.TenantId` must equal it, otherwise `InvalidOperationException`
     (programming error, like the existing duplicate-event check), and nothing is added to the change tracker;
   - no tenant context is resolved: enqueueing is allowed only when the current actor is `Platform` or a
     system scope is open (the reason: a platform action such as onboarding a tenant has no tenant context yet,
     and its events carry the id of the tenant it concerns), otherwise
     `InvalidOperationException`. An integration-event handler scope always has a tenant, so a handler can
     only enqueue events of the tenant it is serving.
3. **The dispatcher sets the tenant for each handler scope** (section 1): per handler, in the scope that
   ADR-0008 section 2 already creates, before `GetRequiredService(handlerType)`. A command a handler sends
   through Mediator therefore runs with the event's tenant, and the query filter of section 5 applies to it.

The "Tenant context on messages and row-level security" item deferred in ADR-0008 is resolved by this section
for the tenant context; row-level security stays deferred (section 8).

### 3. `ITenantOwned`

`Cotejo.Domain.Abstractions.ITenantOwned`: `Guid TenantId { get; }`, a marker for aggregates and entities whose
rows belong to one tenant (ADR-0006 section 8 data). Domain stays free of EF Core and of the current tenant:
an entity receives its `TenantId` in its constructor or factory (supplied by the command handler from
`ITenantContext`), is never given one by infrastructure, and has no public setter for it.

Not tenant-owned (they never implement the marker; an architecture test asserts each):

- `Tenant` and any onboarding record of the `Tenancy` module: they are the registry of tenants, not data
  inside one, so a tenant filter would be meaningless. Tenant principals read only their own `Tenant`, by the id
  from `ITenantContext`; methods that list or search tenants are called only from platform handlers.
- The system tables `messaging.outbox_messages` and `messaging.processed_integration_events` (section 7).
- **API credentials** (ADR-0013): Keycloak clients are the store and Cotejo keeps no table for them, so there
  is no EF entity to filter. Their isolation is the ownership rule of ADR-0011 A7, checked in code against the
  `ITenantContext` tenant.

### 4. Keycloak calls run outside database transactions

A Keycloak call (Admin API or token endpoint) never runs while a database transaction, an open
`ExecutionStrategy` retry block or a joined ambient transaction (ADR-0008 section 1) is active. The
orchestration of such an operation is a sequence of short transactions around the call, as in ADR-0013 section
7 (and any later multi-step operation, such as tenant onboarding, that must be resumable). Consequences for
this ADR:

- The tenant context is per DI scope, not per transaction, so it stays valid across the transactions of one
  operation; no step re-resolves it.
- A transaction/Outbox pipeline behaviour (ADR-0001) wraps commands in a transaction by default; commands that
  call Keycloak opt out of it (ADR-0013 section 7). The architecture test or analyser that enforces this is a
  follow-up task.
- A retrying execution strategy re-runs its block after a transient failure, so a non-idempotent Keycloak call
  inside it would be repeated. Keeping the call outside is therefore required, not only tidy.

### 5. How the tenant reaches a pooled `CotejoDbContext`

Constraints that stay (ADR-0005 note of task #10, ADR-0008): DbContext **pooling** stays; the **retrying
execution strategy** stays and explicit transactions still run inside `Database.CreateExecutionStrategy()`;
`CotejoDbContext` keeps its single `DbContextOptions<CotejoDbContext>` constructor and gets **no** scoped
service injected.

Mechanism:

- `CotejoDbContext` gets a **bound-tenant** member: an internal `Guid? BoundTenantId` plus the internal members
  that read it (`CurrentTenantId`, which **throws** when no tenant is bound and no system scope is open, and
  `IsSystemScope`, section 6). They are plain fields of the context, not constructor parameters.
- A **scoped wrapper** in `Cotejo.Data.MultiTenancy` (indicative name `TenantBoundDbContextLease`) replaces the
  scoped `CotejoDbContext` registration that `AddNpgsqlDbContext` creates: it leases the pooled instance
  through the same pooling machinery, then, **when the scope has a tenant** (`ITenantContext.TryGetTenantId`),
  binds it with `BoundTenantId = tenantId`. When the scope has none (the relay, migrations, platform
  requests), the context stays unbound. On dispose of the scope the binding is cleared before the instance
  returns to the pool, so a context never carries a tenant from one lease to the next. Binding is
  once-per-lease; there is no setter reachable from handlers.
- The wrapper is registered by `AddData()` after `AddNpgsqlDbContext`. `OutboxWriter`, `EfCoreConsumerExecution`
  and every repository keep asking the container for `CotejoDbContext` and get the bound instance.
- **Order in a handler scope** (section 1): the dispatcher sets the tenant, then the handler is resolved, which
  resolves `CotejoDbContext`, which binds the tenant. Resolving `CotejoDbContext` **before** the tenant is set
  leaves it unbound for that scope; the holder's set-once rule makes a later `Set` legal, but the context stays
  unbound and the first filtered query throws. A test covers the order in both fillers.
- The exact hook that reuses the pooling lease (replacing the descriptor, or wrapping the
  `IScopedDbContextLease`) and the exact point where the binding is cleared (`ResetState`/scope dispose) are
  **to verify** against the pinned EF Core 10.0.x by the implementing task; a test of two consecutive leases
  from the same pooled instance with different tenants proves that nothing leaks.

Query filter: each `ITenantOwned` entity type gets the **named** filter `"tenant"`
(`e => e.TenantId == CurrentTenantId`, EF Core 10 named filters), added in `OnModelCreating` by one loop over
the model's entity types that implement `ITenantOwned`, so a module cannot forget it. `CurrentTenantId` is a
member of the context, so EF parametrises it per instance and the compiled query is shared between tenants.
Reading it when nothing is bound throws, so **a query on an `ITenantOwned` type with no tenant bound and no
system scope throws** (this is also how a platform call is treated) instead of returning every tenant's rows. Other filters (e.g. soft
delete) have their own names, so `IgnoreQueryFilters(["tenant"])` removes only this one.

Save-time guard: `CotejoDbContext` overrides `SaveChanges` and `SaveChangesAsync` (the pooling-safe hook; no
injected services) and, for every tracked `ITenantOwned` entry that is `Added`, `Modified` or `Deleted`:

- the entry's `TenantId` must equal `CurrentTenantId` (or the pinned tenant of a system scope, section 6), else
  `InvalidOperationException`; an `Added` entry with `Guid.Empty` throws too (nothing is stamped silently);
- the `TenantId` property of a `Modified` entry must be unchanged: moving a row between tenants is never
  allowed through `SaveChanges`.

The guard catches an entity built for another tenant or loaded under a bypass and saved outside it. Raw SQL
(`ExecuteSqlAsync`, `FromSql`) and `ExecuteUpdate`/`ExecuteDelete` do not go through the change tracker; the
filter still applies to the LINQ ones, and raw SQL is reviewed (section 6).

### 6. The explicit bypass API

There is **one** way to run without the tenant filter, defined in `Cotejo.Data.MultiTenancy`: a system scope on
the context, indicatively `CotejoDbContext.BeginSystemScope(string reason)` (all tenants) and
`BeginSystemScope(Guid tenantId, string reason)` (pinned to one named tenant: queries and the save guard use that
tenant, which is what a platform command writing tenant-owned data needs), each returning an `IDisposable` that restores the
previous state.

- Inside the scope the filter `"tenant"` is ignored (all-tenants form) or pinned (named form), and the
  save-time guard and the outbox rule accept it. Nothing else is bypassed.
- **Nothing else calls `IgnoreQueryFilters(["tenant"])`**, and no code reads the unfiltered set through
  another route (`FromSql` on tenant tables, a second `DbContext`). An architecture test (ADR-0007) allows
  `IgnoreQueryFilters` with the `"tenant"` name only inside the bypass implementation, and `BeginSystemScope`
  only in an allow-list of namespaces (migrations and Development seeders in `Cotejo.Data`, and the
  `Cotejo.Application.Tenancy.Platform` path through the port below). A reviewer rejects any other use.
- **Audited.** Opening a scope writes one structured Information log (event id in the `Cotejo.Data` range of
  ADR-0010 section 3, the `reason` as a fixed code from the caller, **no tenant id value** per ADR-0010 section
  10) and tags the current `Activity` with the same reason; it increments a counter metric of scopes opened,
  by reason. A scope open with no reason, or longer than a single unit of work, is a bug.
- Application code (platform handlers) cannot reference `Cotejo.Data`. The first task that needs it adds a port
  in `Cotejo.Application.Abstractions.MultiTenancy` (indicative `ISystemScope`, implemented in `Cotejo.Data`,
  taking the same `reason`) and no more than that; this ADR fixes the rule, not its shape.
- The named form is the only one a request-scoped (platform) handler may use. The all-tenants form is for
  background and maintenance work only.

### 7. What is not filtered: the outbox and `processed_integration_events`

`messaging.outbox_messages` and `messaging.processed_integration_events` (ADR-0008 sections 6, 9) are **system
relay work**: the relay claims rows of every tenant in one batch, with no tenant context
(`SELECT ... FOR UPDATE SKIP LOCKED`, ADR-0008 section 5), and the consumer idempotency guard keys on
`(consumer_name, event_id)` across tenants. Both are excluded from the filter and from the save guard: their
entities do **not** implement `ITenantOwned`. The outbox `tenant_id` column stays a plain value copied from the
event (section 2); it is not a security boundary. The tenant of a delivered message is established by the
dispatcher setting `ITenantContext` from the **deserialised event**, and from then on every handler-side query
is filtered. The Development seeders (ADR-0008 section 9) write these tables only.

### 8. Row-level security and indexes (later)

- **PostgreSQL row-level security is a possible later layer**, not part of this decision. If adopted it would
  bind the tenant per lease (e.g. `set_config('cotejo.tenant_id', ..., false)` on the open connection from the
  same wrapper that binds `BoundTenantId`, reset on return) and need a database role that is not the table
  owner. Binding in section 5 is deliberately the single point where it would be added. It would also have to
  deal with the system tables of section 7 and with the migration role. It needs its own ADR.
- **Index convention.** Every table of a tenant-owned entity has `tenant_id` as the **leading column** of every
  composite index, and of every unique constraint that is per-tenant (e.g. `(tenant_id, external_id)`). The
  primary key stays the entity's UUID v7 `id`. The filter turns every query into a `tenant_id = @p` predicate,
  so this is what keeps it indexed. A migration review or architecture test checks a tenant-owned table for it;
  it is added with the first tenant-owned entity.

## Alternatives considered

- **Tenant as a handler/repository argument**: explicit, but every forgotten argument is a leak and every
  signature changes. Rejected; the holder fails closed.
- **Dropping DbContext pooling** and injecting the holder into the constructor: simplest, but reverses ADR-0005's
  note and the performance reason for it, for a problem the lease wrapper solves. Rejected.
- **`IDbContextFactory` per tenant call**: keeps pooling but changes every caller and makes the bypass trivial.
  Rejected.
- **Unnamed global filter / `IgnoreQueryFilters()` as the bypass**: drops other filters with it. Rejected; named
  filters (EF Core 10) keep the escape narrow.
- **Stamping `TenantId` at save time** from the context: hides mistakes (a wrong-tenant entity would get
  silently fixed). Rejected; the guard throws and the Domain supplies the id.
- **A mismatch in `OutboxWriter` returning a `Result`**: the mismatch is a programming error, not an
  expected outcome, and `Enqueue` is `void`. Rejected; it throws.
- **The dispatcher using `ITenantResolver`** (active-tenant check): would stop in-flight events of a suspended
  tenant. Rejected; facts already committed are processed.
- **Tenant filter on the outbox and idempotency tables**: the relay would need a bypass on every poll, defeating
  the "explicit" nature of the bypass. Rejected (section 7).
- **API credentials as tenant-owned EF entities** (a mapping table): a second source of truth next to Keycloak.
  Rejected by ADR-0013; no entity, no filter.
- **Per-tenant schemas or databases, or row-level security now**: out of scope; the filter is the v1 guard and
  RLS is a documented later layer.

## Consequences

- New code (follow-up tasks): `ITenantContext`, `ITenantContextSetter`, `ICurrentActor`, `ActorKind` and
  `ITenantResolver` in `Cotejo.Application.Abstractions.MultiTenancy`; the holder and its registration;
  `ITenantOwned` in `Cotejo.Domain.Abstractions`; in `Cotejo.Data`, the lease wrapper, the bound-tenant members,
  the named filter loop, the `SaveChanges` guard and the system scope; the Api step that fills both holders
  through `ITenantResolver`; the dispatcher change; the `OutboxWriter` check.
- `OutboxWriter` and the dispatcher change behaviour: existing tests that enqueue with no tenant context must
  set one (or run as `Platform`/system scope). Handler tests set the tenant through `ITenantContextSetter`.
- Architecture tests (ADR-0007) to add: `ITenantOwned` entities never appear in the outbox/idempotency
  configuration, and `Tenant`, the onboarding request and the system tables do not implement it;
  `IgnoreQueryFilters` with the tenant filter name and `BeginSystemScope` appear only where section 6 allows;
  `Cotejo.Application.Abstractions.MultiTenancy` references no module and no Data/Api type.
- Tests to add with the implementation: two consecutive leases of one pooled instance with different tenants
  (no leak); a query with no tenant bound throws; a cross-tenant `Add`, `Modify` and `TenantId` change are all
  rejected by the guard; `Set` twice throws; the outbox mismatch and missing-tenant cases; handler scopes receive
  `evt.TenantId`; the dispatcher still processes an event for a tenant the resolver would reject.
- QA rejects: a handler that reads a tenant from anywhere but `ITenantContext`; a call to `BeginSystemScope`
  outside the allow-list or without a fixed reason; a Keycloak call inside a transaction or execution-strategy
  block; a composite index on a tenant-owned table without `tenant_id` first.
- A query on a tenant-owned entity from a scope with no tenant (relay, platform request) fails loudly. That is
  intended: such code must use a system scope.
- The filter relies on every access going through `CotejoDbContext`. Raw SQL, `ExecuteUpdate`/`ExecuteDelete`
  and direct `NpgsqlConnection` use are outside the save guard and are review items.
- Row-level security needs its own ADR; this design leaves one binding point for it.

## Open questions

None. Deferred to follow-up tasks (not blocking acceptance):

- The exact EF Core 10.0.x hooks for the lease wrapper and for clearing the binding (section 5, **to verify**).
- The shape of the Application port for the system scope (section 6) and its log event id.
- The architecture or analyser rule for "no Keycloak call inside a transaction" (section 4).
- Row-level security and the index architecture test (section 8).
