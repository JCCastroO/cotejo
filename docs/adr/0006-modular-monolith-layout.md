# 0006. Modular-monolith layout inside the Clean Architecture layers

- Status: Accepted
- Date: 2026-12-04
- Deciders: João Carlos de Castro Oliveira
- Accepted on: 2026-12-04 by João Carlos de Castro Oliveira

## Context

Spec 0001 (`docs/specs/0001-prepare-modules.md`) asks to set the repository up as a modular monolith
with eight modules, which talk to each other only through domain events via the Outbox, never by
calling each other's handlers ("Ledger doesn't know that Reconciliation exists"):

| Module | Responsibility | Aggregates |
|---|---|---|
| Tenancy | Organization, mirrored Keycloak users, SaaS subscription | Tenant, TenantUser |
| Contracts | Acquirer account, versioned fee table, deadlines, anticipation, tolerances | AcquirerAccount, FeeSchedule |
| Ingestion | Webhooks, files, inbox, parsing, report | InboxMessage, FileImport |
| Ledger | The three normalized pathways | Charge, GatewayTransaction, SettlementBatch |
| Reconciliation | Engine, links, divergences, runs | ReconciliationRun, MatchLink, Divergence |
| Closing | Periods, snapshots, adjustment entries | Period, PeriodSnapshot |
| Insights | Dashboard read projections | Read models |
| Audit | Immutable trail | AuditEntry |

At the same time:

- `.devflow/config.md` fixes a layered layout: one `Domain`, one `Application`, and one `Data`,
  `Cache` and `Transport` project each, grouped in the `Domain/`, `Application/`,
  `Infrastructure/` and `Presentation/` solution folders.
- ADR-0004 fixes the project reference graph between those projects. It left open whether the
  infrastructure projects may reference `Application` (where ports would be defined).
- ADR-0001 chose the source-generated `Mediator` library, whose notifications dispatch domain
  events (`IDomainEvent` in `Cotejo.Domain`, adapted in `Cotejo.Application`).
- ADR-0002 placed `Result` / `Result<T>` / `Error` in `Cotejo.Domain`, namespace
  `Cotejo.Domain.Results` (verified in `src/Cotejo.Domain/Results/`).
- `Cotejo.Data` contains one `CotejoDbContext` (namespace `Cotejo.Data`), registered with pooling
  and a retrying execution strategy (ADR-0005 implementation notes).

This ADR records how the module boundaries and the layered layout hold at the same time, before any
module code lands. Outbox/relay/dispatch mechanics are decided separately (ADR-0008), as is the
enforcement through architecture tests (ADR-0007). Broker choice and multi-tenancy/RLS are out of
scope.

## Criteria

| Option | Build cost | Compile-time isolation between modules | Impact on the configured layout | Impact on ADR-0004 |
|---|---|---|---|---|
| **A. Namespace slices inside the existing layer projects** (`Cotejo.Domain.Ledger`, `Cotejo.Application.Ledger`, `Cotejo.Data.Ledger`, ...) | Unchanged: still 8 `src/` projects; incremental builds stay fast | None from the compiler: any type in `Cotejo.Application` can see any other. Isolation must be enforced by architecture tests (ADR-0007) and review | None: same projects, same solution folders | Graph unchanged, apart from the amendment below (infra may reference `Application`) |
| **B. One project per module per layer** (`Cotejo.Ledger.Domain`, `Cotejo.Ledger.Application`, `Cotejo.Ledger.Data`, ...) | High: 8 modules x 3 layers = 24 more projects (plus test projects); slower restore/build, more csproj and DI wiring to maintain | Strong: a module cannot use another module's types unless a `ProjectReference` is added; the compiler enforces the boundary | **Requires a `.devflow/config.md` change**: the layout names exactly one `Domain`, `Application` and `Data` project | ADR-0004's table would have to be rewritten per module (e.g. `Cotejo.Reconciliation.Application` may reference `Cotejo.Ledger.IntegrationEvents` but not `Cotejo.Ledger.Application`) |

## Decision

**Decision (accepted): option A, namespace slices inside the existing layer projects.**
No new project, no change to `.devflow/config.md`. Module isolation is a namespace rule, enforced by
architecture tests (ADR-0007) and QA review instead of the compiler.

### 1. Module root namespaces

Each module has one root namespace per layer, and a folder with the same name in that project:

| Layer project | Module root namespace | Folder |
|---|---|---|
| `Cotejo.Domain` | `Cotejo.Domain.<Module>` | `src/Cotejo.Domain/<Module>/` |
| `Cotejo.Application` | `Cotejo.Application.<Module>` | `src/Cotejo.Application/<Module>/` |
| `Cotejo.Data` | `Cotejo.Data.<Module>` | `src/Cotejo.Data/<Module>/` |

where `<Module>` is one of `Tenancy`, `Contracts`, `Ingestion`, `Ledger`, `Reconciliation`,
`Closing`, `Insights`, `Audit`. In full:

- `Cotejo.Domain.{Tenancy|Contracts|Ingestion|Ledger|Reconciliation|Closing|Insights|Audit}`
- `Cotejo.Application.{Tenancy|Contracts|Ingestion|Ledger|Reconciliation|Closing|Insights|Audit}`
- `Cotejo.Data.{Tenancy|Contracts|Ingestion|Ledger|Reconciliation|Closing|Insights|Audit}`

Sub-namespaces below the root are free (e.g. `Cotejo.Domain.Ledger.Charges`). `Cotejo.Cache` and
`Cotejo.Transport` are cross-cutting adapters with no module slices; if a module-specific adapter is
ever needed there, it uses `Cotejo.Cache.<Module>` / `Cotejo.Transport.<Module>` and follows the
same rules. `Cotejo.Api` is the edge, not a module: it may send requests to any module's
Application layer (ADR-0004 rule 1); grouping endpoints by module in `Cotejo.Api.<Module>` is
allowed.

### 2. Shared kernel

The shared kernel is three namespaces, all inside existing projects:

| Namespace | Project | Contents |
|---|---|---|
| `Cotejo.Domain.Results` | `Cotejo.Domain` | Existing `Result`, `Result<T>`, `Error`, `ErrorKind` (ADR-0002). Not moved. |
| `Cotejo.Domain.Abstractions` | `Cotejo.Domain` | New: `IDomainEvent`, `AggregateRoot` base (holds raised domain events), id factory |
| `Cotejo.Application.Abstractions` | `Cotejo.Application` | New: messaging contracts (e.g. the integration-event marker and the port used to publish integration events; exact shapes in ADR-0008) and other cross-module ports |

**The shared kernel references no module namespace.** No type in these three namespaces may use a
type from any `Cotejo.*.<Module>` namespace. Every module may use the shared kernel.

### 3. Public surface of a module

A module's **only** public surface towards other modules is the namespace
`Cotejo.Application.<Module>.IntegrationEvents` (folder
`src/Cotejo.Application/<Module>/IntegrationEvents/`).

- It holds integration events only: immutable, serializable records with primitive/DTO members.
  They never expose Domain types (aggregates, value objects, domain events) of the producing module.
- They live in **Application**, not Domain: they are serialization contracts, not domain concepts,
  and the consumer handlers that read them live in Application.
- The namespace is called `IntegrationEvents`, not `Contracts`, so that it does not clash with the
  `Contracts` module (`Cotejo.Application.Contracts.Contracts` would be ambiguous).
- Everything else in a module (aggregates, domain events, requests, handlers, repositories,
  services, EF configurations) is private to the module even when the C# type is `public` (C#
  `internal` does not help: all modules share an assembly).

### 4. Module dependency matrix

Consumer <- producers whose integration events it may handle. Any edge not listed is forbidden.

| Consumer | May handle integration events from |
|---|---|
| Tenancy | none |
| Contracts | Tenancy |
| Ingestion | Tenancy |
| Ledger | Tenancy, Ingestion |
| Reconciliation | Tenancy, Contracts, Ledger |
| Closing | Tenancy, Ledger, Reconciliation |
| Insights | Tenancy, Contracts, Ingestion, Ledger, Reconciliation, Closing (all except Audit) |
| Audit | Tenancy, Contracts, Ingestion, Ledger, Reconciliation, Closing, Insights (all) |

The matrix is acyclic. A topological order is Tenancy -> {Contracts, Ingestion} -> Ledger ->
Reconciliation -> Closing -> Insights -> Audit; every consumer only depends on modules earlier in
that order, and nothing consumes Audit.

**Ledger has no reference of any kind to Reconciliation**: no `using`, no type reference, no
handler of its integration events, no read of its tables or schema, no string-based routing to it.
The same holds for every edge missing from the matrix. Adding an edge requires amending this ADR
and must keep the matrix acyclic.

### 5. Communication rule

- **Inside a module**, domain events (`IDomainEvent`, raised by aggregates in
  `Cotejo.Domain.<Module>`) may be dispatched in-process as Mediator notifications (ADR-0001),
  handled in `Cotejo.Application.<Module>`.
- **Across modules**, the only channel is integration events from
  `Cotejo.Application.<Producer>.IntegrationEvents`, written to the outbox in the same transaction
  as the business change and delivered asynchronously (mechanics in ADR-0008). The producer's
  Application layer maps its own domain events to its own integration events.
- No type in module A:
  - sends a Mediator request (command/query) defined by module B;
  - handles module B's domain events (Mediator notification handlers only handle events of their
    own module);
  - injects module B's services, repositories, handlers or `DbSet`s, or reads B's tables;
  - references any type of B other than `Cotejo.Application.B.IntegrationEvents`, and that only if
    the edge A <- B is in the matrix.

### 6. Ports (settles the ADR-0004 open point)

Ports are **defined in `Cotejo.Application`** and **implemented in infrastructure**:

- Repository interfaces (one per aggregate) live in `Cotejo.Application.<Module>` and are
  implemented in `Cotejo.Data.<Module>`.
- Cross-cutting ports (unit of work, integration-event publishing/outbox, cache, clock) live in
  `Cotejo.Application.Abstractions` and are implemented in `Cotejo.Data`, `Cotejo.Cache` or
  `Cotejo.Transport`.
- Consequently `Cotejo.Data`, `Cotejo.Cache` and `Cotejo.Transport` may reference
  `Cotejo.Application` (classic Clean Architecture direction). This is recorded as an amendment in
  ADR-0004. `Domain` stays free of ports and packages.

### 7. Persistence

- **One `CotejoDbContext`** (`Cotejo.Data`) for all modules. Atomic outbox writes need the business
  change and the outbox row in the same context and the same transaction; separate contexts per
  module would need distributed or shared-connection transactions.
- **Per-module configuration folders** `src/Cotejo.Data/<Module>/` (namespace
  `Cotejo.Data.<Module>`) holding that module's `IEntityTypeConfiguration<T>` classes and
  repository implementations. `CotejoDbContext` applies them with
  `ApplyConfigurationsFromAssembly`.
- **One PostgreSQL schema per module**: `tenancy`, `contracts`, `ingestion`, `ledger`,
  `reconciliation`, `closing`, `insights`, `audit`, plus `messaging` for the outbox (and inbox, if
  ADR-0008 adds one). Every entity configuration sets its schema explicitly; no module table goes
  in `public`.
- No foreign keys and no joins across module schemas. A module refers to another module's entity
  only by id (a value carried in integration events).
- One migrations history for the single context (layout of the migrations folder is decided by the
  first task that adds a migration).

### 8. Synchronous reads of another module's data

**Decision: local projections fed by integration events; no public query surface between
modules.**

Example: Reconciliation needs Contracts' fee schedules to recalculate each step. Reconciliation
keeps a **local, versioned copy** of fee schedules in its own schema (`reconciliation`), updated by
handlers in `Cotejo.Application.Reconciliation` that consume
`Cotejo.Application.Contracts.IntegrationEvents` (e.g. a "fee schedule version published" event).
The events carry the full data needed (event-carried state transfer) including the validity
period, so Reconciliation picks the version in force at the transaction date without asking
Contracts. The same pattern applies to every other read across modules (e.g. Insights read models).

A synchronous query (a Mediator request into Contracts, or a public query interface) would break the
communication rule in section 5 and couple the runtime availability of Reconciliation to Contracts.

## Alternatives considered

- **Project per module per layer (option B)**: compile-time isolation for free, but triples the
  project count, slows builds, conflicts with the layout in `.devflow/config.md` (which would have
  to change) and forces a per-module rewrite of ADR-0004. Can be revisited later: moving a namespace
  slice into its own project is mechanical as long as the namespace rules here are respected.
- **One project per module containing all its layers** (vertical slice projects): also breaks the
  configured layout, and mixes Domain with infrastructure packages inside one project, against
  ADR-0004 rule 3.
- **Integration events in `Cotejo.Domain`**: they are wire contracts, not domain concepts; placing
  them in Domain would make Domain types serialization-bound and still leave the consumer handlers
  in Application.
- **A dedicated `IntegrationEvents` / `SharedKernel` project**: cleaner packaging, but changes the
  layout; rejected for the same reason ADR-0002 rejected a `SharedKernel` project.
- **Naming the public namespace `Contracts`**: common in the literature, but collides with the
  Contracts module.
- **Repository interfaces in `Cotejo.Domain`** (infrastructure references only Domain): keeps
  ADR-0004 as is, but leaves nowhere for non-domain ports (outbox, cache, unit of work) except
  Domain, which would pull application concerns into Domain.
- **One DbContext per module**: stronger data isolation, but the outbox row and the business change
  could no longer be committed atomically through one context; rejected.
- **Single schema with table prefixes**: simpler migrations, but weaker isolation and no
  per-module permissions later; rejected.
- **Public query surface per module** (e.g. `Cotejo.Application.Contracts.Queries`) for synchronous
  reads: simpler and always fresh, but it is a direct call between modules, creates runtime
  coupling and would make the matrix carry request edges too; rejected.

## Consequences

- No new projects; `.devflow/config.md` is unchanged. Module skeleton tasks create the folders and
  namespaces listed in section 1 and the shared kernel in section 2.
- ADR-0004 is amended (see its "Amendment (ADR-0006)" section): `Data`, `Cache` and `Transport` may
  reference `Application`, and `Cotejo.ArchitectureTests` may reference every `src/` project except
  `AppHost`.
- The compiler does not protect module boundaries. ADR-0007 must add architecture tests in
  `Cotejo.ArchitectureTests` asserting: the shared kernel references no module namespace; a module
  references another module only through `IntegrationEvents` and only along matrix edges; Ledger
  never references Reconciliation. Until then, QA checks these rules on every PR.
- Cross-module data is eventually consistent. Consumers must tolerate events arriving late or more
  than once (idempotency and ordering are ADR-0008 concerns), and a new consumer needs a way to
  build its projection from past events (replay/backfill, also ADR-0008).
- Integration events are versioned contracts: changing one is a breaking change for its consumers.
- Every entity configuration must set its schema; a new module needs a new schema name here.
- Insights and Audit consume many events; they must never publish events that earlier modules
  consume, or the matrix becomes cyclic.

## Open questions

None blocking acceptance. Deferred to other ADRs:

- Outbox table shape, relay, dispatch, idempotency, ordering and replay: ADR-0008.
- Architecture-test library and exact rules: ADR-0007.
- Broker choice (RabbitMQ vs PostgreSQL as queue) and multi-tenancy/RLS: separate tasks.
