# 0005. Accepted libraries: FluentValidation, NSubstitute, Testcontainers

- Status: Accepted
- Date: 2026-12-03
- Deciders: João Carlos de Castro Oliveira
- Accepted on: 2026-12-03 by João Carlos de Castro Oliveira

## Context

Besides the mediator (ADR-0001), the result type (ADR-0002) and the assertion library (ADR-0003),
three new dependencies were requested:

- FluentValidation, for validating commands/queries in a mediator pipeline behaviour.
- NSubstitute, for test doubles in unit tests.
- Testcontainers, for running PostgreSQL, Redis and RabbitMQ in integration tests.

Each new dependency must have its licence and allowed layer written down before code depends on it
(ADR-0004 governs project references; this ADR governs these packages).

## Criteria

| Library | Licence for commercial use (financial product) and cost | Maintained / supports net10 | Cost to migrate away later | Layer allowed to reference it |
|---|---|---|---|---|
| FluentValidation | Apache-2.0, free | Maintained; net10 **to verify** on nuget.org | Medium: validators are per request, but isolated behind one pipeline behaviour | `Cotejo.Application` only (and its test project) |
| NSubstitute | BSD-3-Clause, free | Maintained; net10 **to verify** | Low-medium: confined to unit tests | Test projects only |
| Testcontainers (for .NET, plus module packages e.g. PostgreSql/Redis/RabbitMq) | MIT, free | Maintained; net10 **to verify**; needs a Docker-compatible runtime on dev machines and CI | Low: confined to integration-test fixtures | Test projects only (`*.IntegrationTests`) |

## Decision

**Decision (accepted): accept all three, restricted as follows.**

1. **FluentValidation (Apache-2.0)**: referenced only by `Cotejo.Application`. Validators sit next
   to the request they validate. A validation pipeline behaviour (ADR-0001) runs them and turns
   failures into `Error` values of kind `Validation` (ADR-0002); validators never throw for
   control flow. `Domain` keeps its own invariants and does not reference FluentValidation;
   `Api` registers validators only through `AddApplication()`. The FluentValidation ASP.NET Core
   auto-validation integration is not used.
2. **NSubstitute (BSD-3-Clause)**: referenced only by projects under `test/`. Prefer real domain
   objects and fakes for simple ports; substitute only collaborators across layer boundaries.
3. **Testcontainers (MIT)**: referenced only by `*.IntegrationTests` projects under `test/`.
   Container images are pinned to explicit tags matching the versions used by AppHost.

Exact package IDs and versions to pin are **to verify** on nuget.org by the installing tasks and
recorded here when Accepted.

Accepted on: 2026-12-03 by João Carlos de Castro Oliveira.

## Alternatives considered

- **Validation**: DataAnnotations (built-in, but attribute-based and tied to models, weak for
  cross-field rules); hand-written validation in handlers (no dependency, more boilerplate).
- **Mocking**: Moq (licensing/telemetry controversy around the SponsorLink episode, exact current
  status **to verify**); FakeItEasy (MIT, comparable); hand-written fakes only (no dependency,
  more code).
- **Integration infrastructure**: shared docker-compose environment (manual, state leaks between
  runs); Aspire testing host (`Aspire.Hosting.Testing`) running the whole AppHost — useful for
  end-to-end tests, may be considered in its own ADR; in-memory providers (do not behave like
  PostgreSQL; rejected for a financial product).

## Consequences

- QA rejects a FluentValidation reference outside `Cotejo.Application` (and its test project), and
  NSubstitute/Testcontainers references outside `test/`.
- Developers and CI need Docker (or a compatible runtime) for integration tests.
- Integration tests are slower; the test tasks should share one container per test collection
  (xUnit collection/class fixtures).
- Installing the packages is done by follow-up tasks, not by this ADR.

## Open questions (human to resolve before acceptance)

- Confirm acceptance of each library and the layer restrictions above.
- Exact package IDs/versions and net10 support, verified on nuget.org.

## Implementation notes

Added by task CU-wdx6zfcya7 (does not change the decision above).

- FluentValidation packages, checked on nuget.org on 2026-12-04 (latest stable):
  - `FluentValidation` 12.2.0 (published 2026-10-10), Apache-2.0. Targets `net8.0`, so it runs
    on `net10.0`.
  - `FluentValidation.DependencyInjectionExtensions` 12.2.0 (published 2026-10-10), Apache-2.0.
    Targets `net8.0`; depends on `FluentValidation` 12.2.0 and
    `Microsoft.Extensions.DependencyInjection.Abstractions` >= 2.1.0.
  - Versions pinned in `Directory.Packages.props`; both packages referenced only by
    `Cotejo.Application` (other projects see them only transitively).
- net10 support confirmed by building and testing the solution on `net10.0`.
- `AddApplication()` calls `AddValidatorsFromAssembly(typeof(DependencyInjection).Assembly)`, so
  only validators declared in the Application assembly are registered, with the library's
  default scoped lifetime (matches the scoped mediator).
- The validation pipeline behaviour that turns failures into `Error` values is a follow-up task.
- Testcontainers is not installed yet.

Added by task CU-wdx6zfcya9 (does not change the decision above).

- NSubstitute packages, checked on nuget.org on 2026-12-04 (latest stable):
  - `NSubstitute` 6.2.0 (published 2026-08-11), BSD-3-Clause. Targets `net8.0` and
    `netstandard2.0`, so it runs on `net10.0`; depends on `Castle.Core` 5.1.1 (Apache-2.0).
  - `NSubstitute.Analyzers.CSharp` 1.0.17 (published 2024-02-11), MIT (licence file in the
    package). Roslyn analyzer (`developmentDependency`), targets `netstandard2.0`; referenced
    with `PrivateAssets=all` so it never flows to other projects.
  - Versions pinned in `Directory.Packages.props`; both packages referenced only by
    `Cotejo.Domain.UnitTests` and `Cotejo.Application.UnitTests`, which also get a global
    `using NSubstitute;`. No project under `src/` references them.
- net10 support confirmed by building and testing the solution on `net10.0`; each unit test
  project has one smoke test using a substitute (`TestingToolsSmokeTests`).

Added by task #11 (does not change the decision above).

- Testcontainers packages, checked on nuget.org on 2026-12-04 (latest stable):
  - `Testcontainers.PostgreSql` 4.17.0 (published 2026-11-16), MIT. Targets `net10.0`, `net9.0`,
    `net8.0` and `netstandard2.0/2.1`; depends on `Testcontainers` 4.17.0 (MIT), which brings
    `Docker.DotNet.Enhanced`, `SSH.NET` and `SharpZipLib`.
  - Version pinned in `Directory.Packages.props`; referenced only by
    `Cotejo.Data.IntegrationTests`. `Testcontainers.Xunit` is not used: it targets xUnit v3 and the
    test projects run xUnit v2.
- `Npgsql` 10.0.4 (PostgreSQL licence), pinned centrally and referenced only by
  `Cotejo.Data.IntegrationTests` for the `SELECT 1` smoke test. The 10.x line is used to stay on
  `Microsoft.Extensions.*` 10.x (Npgsql 11 depends on 11.x). This ADR does not list Npgsql; it
  is the PostgreSQL driver implied by the EF Core + PostgreSQL stack and will come in through
  `Npgsql.EntityFrameworkCore.PostgreSQL` when `Cotejo.Data` gets its DbContext.
- Image pinned to `docker.io/library/postgres:18.6`, the default tag of
  `Aspire.Hosting.PostgreSQL` 17.0.1 used by the AppHost (read from the package). Bump both together.
- `PostgreSqlFixture` (collection fixture `PostgreSqlCollection`) starts one container for the
  Data integration tests. Startup runs through `DockerGuard`, which turns a missing Docker endpoint
  (`DockerUnavailableException`) or a startup longer than 3 minutes into a
  `DockerNotAvailableException` whose message starts with "Docker is not available".

Added by task #12 (does not change the decision above).

- `Testcontainers.Redis` 4.17.0 (MIT), checked on nuget.org on 2026-12-04 (latest stable); same
  version line as `Testcontainers.PostgreSql`. Pinned in `Directory.Packages.props`; referenced
  only by `Cotejo.Cache.IntegrationTests`.
- `StackExchange.Redis` 2.13.17 (MIT), pinned centrally and referenced only by
  `Cotejo.Cache.IntegrationTests` for the SET/GET smoke test. This ADR does not list it; it is the
  Redis client named by ADR-0004 for `Cotejo.Cache`. 2.13.17 is the version `Aspire.StackExchange.Redis`
  and `Aspire.Hosting.Redis` 17.0.1 depend on (3.x is available but would diverge from Aspire).
- Image pinned to `docker.io/library/redis:8.10`, the default tag of `Aspire.Hosting.Redis` 17.0.1
  used by the AppHost (read from the package). Bump both together.
- `RedisFixture` (collection fixture `RedisCollection`) starts one container for the Cache
  integration tests through a copy of `DockerGuard` (ADR-0004 lets a test project reference only
  the project under test, so the guard is duplicated rather than moved to a shared project). The
  Cache copy also disposes a container that finishes starting after the timeout, and reports a
  timeout as `ContainerStartupTimeoutException` whose message mentions a possibly slow first image
  pull instead of claiming Docker is not available.

Added by task #13 (does not change the decision above).

- `Testcontainers.RabbitMq` 4.17.0 (MIT), checked on nuget.org on 2026-12-04 (latest stable); same
  version line as the other Testcontainers modules. Pinned in `Directory.Packages.props`; referenced
  only by `Cotejo.Transport.IntegrationTests`.
- `RabbitMQ.Client` 7.2.2 (Apache-2.0 / MPL-2.0 dual licence), pinned centrally and referenced only
  by `Cotejo.Transport.IntegrationTests` for the publish/consume smoke test. This ADR does not list
  it; it is the RabbitMQ client named by ADR-0004 for `Cotejo.Transport`. 7.2.2 is the version
  `Aspire.Hosting.RabbitMQ` 17.0.1 depends on (7.3.0 is available but would diverge from Aspire).
- Image pinned to `docker.io/library/rabbitmq:4.4`, the default tag of `Aspire.Hosting.RabbitMQ`
  17.0.1 used by the AppHost without the management plugin (read from the package). Bump both
  together.
- `RabbitMqFixture` (collection fixture `RabbitMqCollection`) starts one container for the
  Transport integration tests through a third copy of `DockerGuard` (same reason as task #12), with
  the same `DockerNotAvailableException` / `ContainerStartupTimeoutException` behaviour.

Added by task #10 (does not change the decision above).

- Aspire client integrations, checked on nuget.org on 2026-12-04, all on the 17.0.1 line used by the
  AppHost hosting packages; each is MIT and targets `net10.0` (and `net11.0`). Pinned in
  `Directory.Packages.props` and referenced only by the infrastructure project that owns it
  (ADR-0004 rule 3):
  - `Aspire.Npgsql.EntityFrameworkCore.PostgreSQL` 17.0.1 -> `Cotejo.Data`. On `net10.0` it brings
    `Npgsql.EntityFrameworkCore.PostgreSQL` 10.0.4, `Npgsql.DependencyInjection` 10.0.4 and
    `Npgsql.OpenTelemetry` 10.0.4 (same 10.x line as the `Npgsql` test pin).
  - `Aspire.StackExchange.Redis` 17.0.1 -> `Cotejo.Cache`; depends on `StackExchange.Redis` 2.13.17
    (same as the test pin). `Aspire.StackExchange.Redis.DistributedCaching` is not used (not decided).
  - `Aspire.RabbitMQ.Client` 17.0.1 -> `Cotejo.Transport`; depends on `RabbitMQ.Client` 7.2.2 (same
    as the test pin).
- `Microsoft.Extensions.Hosting` 10.0.15 (MIT, part of .NET), pinned centrally and referenced only by
  the three `*.IntegrationTests` projects, so registration tests can build a host with
  `Host.CreateEmptyApplicationBuilder` and in-memory `ConnectionStrings:<name>`.
- `AddData`, `AddCache` and `AddTransport` (`IHostApplicationBuilder` extensions) use the AppHost
  resource names `cotejo`, `cache` and `messaging` as connection names and keep each integration's
  default health check, tracing and metrics. The Api calls them after `AddServiceDefaults()`.
- `AddNpgsqlDbContext` enables DbContext pooling and a retrying execution strategy: explicit
  transactions (Outbox) must run inside `Database.CreateExecutionStrategy()`, and `CotejoDbContext`
  must keep a single `DbContextOptions<CotejoDbContext>` constructor without scoped services.

Added by task #14 (does not change the decision above).

- `Microsoft.AspNetCore.Mvc.Testing` 10.0.15 (MIT, part of ASP.NET Core), pinned centrally on the
  same 10.0.x patch as the other `Microsoft.*` test pins and referenced only by
  `Cotejo.Api.IntegrationTests`, together with the three Testcontainers modules (4.17.0).
- `ApiFixture` (collection fixture `ApiCollection`) starts PostgreSQL, Redis and RabbitMQ in
  parallel through a fourth copy of `DockerGuard`, with the same image tags as the Data, Cache and
  Transport fixtures, and builds `CotejoApiFactory` (`WebApplicationFactory<Program>`). The factory
  runs the Api in `Development` (`/health` is mapped only there) and sets
  `ConnectionStrings:cotejo`, `ConnectionStrings:cache` and `ConnectionStrings:messaging` with
  `UseSetting`, so the Aspire client integrations see them while `Program.cs` runs. `Program` is
  public on net10 without a `public partial class Program;` declaration.

Added by task #28 (does not change the decision above).

- `Microsoft.EntityFrameworkCore.Design` 10.0.15 (MIT, part of EF Core), checked on nuget.org on
  2026-12-04: 10.0.15 is the EF Core version `Npgsql.EntityFrameworkCore.PostgreSQL` 10.0.4 resolves
  to in `Cotejo.Data` (`Microsoft.EntityFrameworkCore` / `.Relational` 10.0.15) and the latest 10.0.x.
  Pinned in `Directory.Packages.props`; referenced only by `Cotejo.Data` with `PrivateAssets="all"`
  (ADR-0008 section 9), checked by `DesignPackageRulesTests` in the architecture tests.
- `dotnet-ef` 10.0.15 pinned in the local tool manifest `.config/dotnet-tools.json` (restore with
  `dotnet tool restore`). `Microsoft.EntityFrameworkCore.Tools` is not used. Commands run with
  `Cotejo.Data` as both project and startup project, e.g.
  `dotnet ef migrations add <Name> --project src/Cotejo.Data --startup-project src/Cotejo.Data --output-dir Migrations`;
  `CotejoDesignTimeDbContextFactory` builds the context (`ConnectionStrings__cotejo` when set,
  otherwise a password-less `localhost` placeholder).
- Migration lock (EF Core 9+), verified against Npgsql EF 10.0.4 and PostgreSQL 18.6: `MigrateAsync`
  runs `LOCK TABLE messaging."__EFMigrationsHistory" IN ACCESS EXCLUSIVE MODE` in its transaction.
  **Corrected by task #32:** that table lock is released when each migration's transaction commits, so
  it does not serialize a whole run. With one pending migration two contexts happened to apply it once;
  with two or more, a second context takes the lock after the first migration, sees the next one as
  pending and applies it together with the first context (`42P07 relation already exists`). Concurrency
  is therefore guaranteed by a PostgreSQL **session advisory lock** instead:
  `CotejoMigrations.MigrateCotejoDatabaseAsync(this DatabaseFacade, CancellationToken)` in `Cotejo.Data`
  opens the context's connection, runs `SELECT pg_advisory_lock(CotejoMigrations.AdvisoryLockKey)`, runs
  `MigrateAsync` on that connection and releases the lock with `pg_advisory_unlock` (PostgreSQL also
  releases it if the session ends). Every runtime migrate path must call it, never `MigrateAsync`
  directly; `ConcurrentMigrationTests` checks that two contexts migrating together through it apply
  each migration once. Migration bundles and SQL scripts applied by a deployment step do not take this
  lock and must not run concurrently with each other or with a migrating instance.
- `CotejoDbContext` keeps its single `DbContextOptions<CotejoDbContext>` constructor (pooling note of
  task #10). Provider options shared by `AddData`, the design-time factory and the tests (today only
  the migrations history table `messaging."__EFMigrationsHistory"`) live in
  `CotejoDbContextOptions.ConfigureNpgsql`; `AddData` passes them through the Aspire
  `configureDbContextOptions` callback, which keeps the Aspire retrying execution strategy.

Added by task #53 (does not change the decision above).

- API documentation packages (`Microsoft.AspNetCore.OpenApi`, `Swashbuckle.AspNetCore.SwaggerUI`) are
  decided in ADR-0009, not here; they are referenced only by `Cotejo.Api`.

Added by task #118 (does not change the decision above).

- `Aspire.Hosting.Keycloak` 17.0.1-preview.1.26602.2 (MIT), checked on nuget.org on 2026-12-07. It
  is a **prerelease**: no stable 17.0.1 exists for this package, and ADR-0011 section 11 accepts it
  because it is referenced by `Cotejo.AppHost` only (local orchestration, never ships). Targets
  `net10.0`. Pinned exactly in `Directory.Packages.props`; an architecture test
  (`KeycloakHostingPackageRulesTests`) keeps it out of every other project.
  `Aspire.Keycloak.Authentication` is not used anywhere.
- Image pinned to `quay.io/keycloak/keycloak:26.8` (Apache-2.0), the default tag of
  `Aspire.Hosting.Keycloak` 17.0.1-preview.1.26602.2 (read from the package). The AppHost sets it
  explicitly with `WithImageTag("26.8")`. Bump both together.
- The admin password is the secret parameter `keycloak-admin-password` (user-secrets key
  `Parameters:keycloak-admin-password`); nothing is committed. There is no data volume: Keycloak
  state is discarded on restart and the realm file (a later task) is the only source of truth.

Added by task #119 (does not change the decision above).

- `Microsoft.AspNetCore.Authentication.JwtBearer` 10.0.15 (MIT), pinned in `Directory.Packages.props` on
  the same 10.0.x patch as the other Microsoft ASP.NET Core pins, as ADR-0011 sections 9 and 11 decide.
  Referenced only by `Cotejo.Api`; `AuthenticationPackageRulesTests` keeps `Microsoft.AspNetCore.Authentication.*`
  out of every other project. Tests mint tokens with the `Microsoft.IdentityModel` types it brings in
  transitively, so no extra test package is added.

Added by task #128 (does not change the decision above).

- `Microsoft.Extensions.Http.Resilience` 10.10.0 (MIT), already pinned in `Directory.Packages.props` for
  `Cotejo.ServiceDefaults`, is now also referenced by `Cotejo.Identity` (ADR-0013 section 4). It brings
  `Microsoft.Extensions.Http`, which `AddHttpClient` needs, and the `HttpStandardResilienceOptions` type used
  to disable retries for unsafe methods and to set the 10 s attempt and 30 s total timeouts. No Keycloak
  client library is added: the Admin API client is a plain typed `HttpClient`.

Added by task #129 (does not change the decision above).

- `Testcontainers.Keycloak` 4.17.0 (MIT), checked on nuget.org on 2026-12-07, the same release line as the
  other Testcontainers modules pinned above. Targets `net10.0`, `net9.0`, `net8.0` and `netstandard2.0/2.1`; depends on
  `Testcontainers` 4.17.0. Pinned in `Directory.Packages.props` and referenced only by
  `Cotejo.Identity.IntegrationTests` (the "test projects only" restriction above holds).
- The fixture (`KeycloakFixture`, collection `Keycloak`) starts `quay.io/keycloak/keycloak:26.8`, the tag the
  AppHost pins (bump both together), and imports the Development realm file
  `src/Cotejo.AppHost/Keycloak/cotejo-realm.json` with `--import-realm`, so the adapter is tested against the same
  realm the AppHost imports. Startup runs through the same `DockerGuard` as the other integration test projects.
- Finding from these tests, on the pinned Keycloak 26.8.2: a token for the Admin REST API needs the
  `kc-admin-api` client scope, and a client administrator without `manage-realm` (the provisioner) may only create
  protocol mappers whose type is in the realm attribute `allowedProtocolMapperTypesForClientAdministrators`. The realm file sets both
  (the attribute lists `oidc-hardcoded-claim-mapper`, `oidc-hardcoded-role-mapper` and `oidc-audience-mapper`). Any
  non-Development realm must set the same, or "create client" answers 403 and the provisioner keeps
  `manage-clients` only (ADR-0011 section 5).

Added by task #141 (does not change the decision above).

- Mailpit `docker.io/axllent/mailpit:v1.34.1` (MIT), no new NuGet package. The AppHost adds it with
  `AddContainer("mailpit", ...)` in Development only (SMTP 1025, web UI 8025, no volume), and the realm file points
  the realm SMTP at host `mailpit`, port 1025 (ADR-0014 section 7). The tag is an explicit version, never `latest`;
  `KeycloakFixture` starts the same tag through the generic Testcontainers API on a network shared with Keycloak.
  Bump both together.
