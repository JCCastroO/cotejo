# 0004. Project reference graph follows the configured dependency rule

- Status: Accepted
- Accepted on: 2026-12-03 by João Carlos de Castro Oliveira
- Date: 2026-12-03
- Note: numbers 0001 (mediator), 0002 (Result<T>) and 0003 (assertion library) are reserved for the ADRs produced by task T2.

## Context

`.devflow/config.md` sets the style to Clean Architecture with this dependency rule:
"`Api` depends on `ServiceDefaults`, `Data`, `Cache`, `Transport` and `Application` to configure all as
Dependency Injection and `Application` depends on `Domain`."

The current solution deviates from it in one place: `src/Cotejo.Api/Cotejo.Api.csproj` has a direct
`ProjectReference` to `Cotejo.Domain`, which the rule does not list. Upcoming tasks (Aspire hosting,
client integrations, mediator, Result<T>) will add references and packages, so the allowed graph
needs to be written down before they land.

The direction between the infrastructure projects (`Data`, `Cache`, `Transport`) and `Application`
is not stated by the config and is NOT decided here (see "Open points").

## Decision

The project reference graph is:

| Project | May reference (ProjectReference) |
|---|---|
| `Cotejo.Domain` | nothing |
| `Cotejo.Application` | `Cotejo.Domain` |
| `Cotejo.Data`, `Cotejo.Cache`, `Cotejo.Transport` | inner layers only (`Domain` today; see Open points). Never `Api`, `ServiceDefaults`, `AppHost`, or each other |
| `Cotejo.ServiceDefaults` | no Cotejo project |
| `Cotejo.Api` | exactly `ServiceDefaults`, `Data`, `Cache`, `Transport`, `Application` |
| `Cotejo.AppHost` | `Cotejo.Api` only, as an Aspire project resource (orchestration, not a code dependency) |
| Test projects | the project under test (and whatever that pulls in transitively) |

Rules:

1. The direct `Cotejo.Api -> Cotejo.Domain` reference is removed. Domain types remain reachable from
   `Api` transitively through `Application`; that is accepted, but `Api` code should talk to
   `Application` (requests/results), not to aggregates directly.
2. `Cotejo.Domain` takes no package references unless an ADR explicitly accepts one (relevant to
   ADR-0002 if a NuGet Result type is placed in Domain).
3. Framework/infrastructure packages (EF Core, Npgsql, StackExchange.Redis, RabbitMQ.Client, Aspire
   client integrations) live only in the infrastructure project that owns them, never in `Domain`
   or `Application`.
4. Composition happens only in `Api` via extension methods exposed by each layer
   (`AddApplication`, `AddData`, `AddCache`, `AddTransport`, `AddServiceDefaults`).

## Alternatives considered

- Keep `Api -> Domain`: harmless at compile time (it is transitive anyway) but contradicts the
  written rule and invites the edge to depend on aggregates directly.
- Block transitive access (`DisableTransitiveProjectReferences` / `PrivateAssets="all"`): stronger,
  but forces `Api` to re-reference types used in Application contracts; not worth it now.

## Consequences

- One-line csproj change in `Cotejo.Api` (can ride with T3 or any early task).
- QA checks every PR touching a `.csproj` against the table above.
- Optional follow-up: an architecture test in an existing test project using
  `Assembly.GetReferencedAssemblies()` (no new package) asserting the table. Adding an
  architecture-test library (NetArchTest, ArchUnitNET) would need its own ADR.

## Open points (need a human decision, not settled by config)

- Whether `Data`/`Cache`/`Transport` reference `Application` (implementing ports such as
  repositories, unit of work, cache and message publisher/outbox interfaces defined there) or only
  `Domain` (repository interfaces in Domain). Classic Clean Architecture points infrastructure at
  `Application`; the config is silent.

  Settled by ADR-0006: see "Amendment (ADR-0006)" below.

## Amendment (ADR-0006)

- Accepted on: 2026-12-04 by João Carlos de Castro Oliveira
- Source: `docs/adr/0006-modular-monolith-layout.md`

1. **Open point settled**: ports (repositories, unit of work, integration-event publishing/outbox,
   cache) are defined in `Cotejo.Application` and implemented in infrastructure. The row for the
   infrastructure projects becomes:

   | Project | May reference (ProjectReference) |
   |---|---|
   | `Cotejo.Data`, `Cotejo.Cache`, `Cotejo.Transport` | `Cotejo.Application` and `Cotejo.Domain` (directly or transitively through `Application`). Never `Api`, `ServiceDefaults`, `AppHost`, or each other |

2. **Test-project row**: the "Test projects" row stays as is, with one exception:
   `Cotejo.ArchitectureTests` may reference every project under `src/` except `Cotejo.AppHost`
   (i.e. `Domain`, `Application`, `Data`, `Cache`, `Transport`, `ServiceDefaults`, `Api`), so it
   can check the reference graph and the module namespace rules of ADR-0006 across all
   assemblies. The architecture-test library and rules themselves are decided in ADR-0007.

Rules 1-4 above are unchanged.

## Amendment (ADR-0013)

- Accepted on: 2026-12-07 by João Carlos de Castro Oliveira
- Source: `docs/adr/0013-self-service-api-credentials.md` section 1; `.devflow/config.md` already lists it.

1. **New infrastructure project**: `Cotejo.Identity` (`Infrastructure/` solution folder) owns the calls to
   the identity provider's Admin REST API. Its row equals the infrastructure row:

   | Project | May reference (ProjectReference) |
   |---|---|
   | `Cotejo.Identity` | `Cotejo.Application` and `Cotejo.Domain` (directly or transitively through `Application`). Never `Api`, `ServiceDefaults`, `AppHost`, `Data`, `Cache` or `Transport` |

2. **`Cotejo.Api` row** becomes exactly `ServiceDefaults`, `Data`, `Cache`, `Transport`, `Identity`,
   `Application`.
3. **Test-project row**: `Cotejo.ArchitectureTests` may also reference `Cotejo.Identity`.
4. **Rule 4** gains `AddIdentity` in the list of composition extension methods.

Rules 1-3 above are unchanged.
