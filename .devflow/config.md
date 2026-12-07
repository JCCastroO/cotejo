# devflow config

## Project

- Name: `Cotejo`
- Description: `Conciliator of signatures and payments` | `Three systems tell the story of the same money and no equal account. The match receives the three versions, recalculates each step from the contract and returns the difference in reais, with a name and owner.`
- Default branch: `main`

## Task manager

- Tool: `github-issues`
- Location: `JCCastroO/cotejo + project 5`
- Status mapping:
  - Backlog: Backlog
  - Ready: Ready
  - In Progress: In Progress
  - In Review: In Review
  - Done: Done
- Task text language: `English`

## Product

- Users / audience: `Financial Systems`
- Max task size: `one PR, under one day of work`
- Extra definition of done: `none`

## Stack

- Language: `C# 14` / `.NET 10`
- Frameworks: `ASP.NET Core`, `EF Core`
- Data / messaging: `PostgreSQL`, `Redis`, `RabbitMQ`
- Identity: `Keycloak` (single realm `cotejo`, `tenant_id` claim; ADR-0011)
- Test framework: `xUnit`
- Build: `dotnet build`
- Test: `dotnet test`
- Lint/format: `Roslyn analyzers CA1848, CA2254 and CA1727 are enforced as errors for src/ projects through .editorconfig by dotnet build (ADR-0010); no formatter`

## Architecture

- Style: `Clean Architecture`
- Layout:
  - On root we have:
    - `src/` where we add all source projects.
    - `test/` where we add all test projects.
  - On solution we have:
    - `Presentation/` where we add `Api` .NET WebApi project, `AppHost` .NET Aspire project and `ServiceDefaults` .NET Library project.
    - `Application/` where we add `Application` .NET Library project.
    - `Domain/` where we add `Domain` .NET Library project.
    - `Infrastructure/` where we add `Data` .NET Library project for database, `Cache` .NET Library project for redis cache, `Transport` .NET Library project for the message broker and `Identity` .NET Library project for the Keycloak Admin API (ADR-0013).
    - `Tests/` where we add all test projects on solution.
  - The .NET projects will be Clean Architecture layers and will has the correspondent behavior and responsibility.
- Dependency rule: `Api` depends on `ServiceDefaults`, `Data`, `Cache`, `Transport`, `Identity` and `Application` to configure all as Dependency Injection and `Application` depends on `Domain`.
- Patterns to use: `Mediator` | `Repository` per aggregate | `Result<T>` | `Outbox` | `TDD`
- Patterns to avoid: `none`
- ADR folder: docs/adr

## Conventions

- Naming: `none`
- Error handling: `Result<T>` inside, `ProblemDetails` at the API edge
- Logging / observability: `Structured Logs`, `OpenTelemetry`
- API style: `/api/v1/` prefix

## Agent notes

### product-owner

- `none`

### architect

- `none`

### developer

- `none`

### qa-reviewer

- `none`
