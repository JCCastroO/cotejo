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
