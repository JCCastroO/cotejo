# 0010. Logging, telemetry and error-contract conventions

- Status: Accepted
- Date: 2026-12-05
- Deciders: João Carlos de Castro Oliveira
- Accepted on: 2026-12-05 by João Carlos de Castro Oliveira

## Context

`.devflow/config.md` sets "Logging / observability: `Structured Logs`, `OpenTelemetry`" and "Error
handling: `Result<T>` inside, `ProblemDetails` at the API edge". What exists today (verified in `src/`):

- `Cotejo.ServiceDefaults` (`Extensions.cs`) wires OpenTelemetry logging (`IncludeFormattedMessage`,
  `IncludeScopes`), tracing (`AddSource(ApplicationName)`, `AddSource("Cotejo.*")`, ASP.NET Core and
  HttpClient instrumentation, health endpoints filtered out) and metrics (ASP.NET Core, HttpClient,
  runtime), and an OTLP exporter when `OTEL_EXPORTER_OTLP_ENDPOINT` is set. No `AddMeter` for Cotejo meters.
- `Cotejo.Data.Messaging` already uses `[LoggerMessage]` (no explicit `EventId`) and owns the
  `ActivitySource` `Cotejo.Outbox` through `OutboxTelemetry` (ADR-0008, task #34 note).
- `Cotejo.Application` has no logging or telemetry yet and references no `Microsoft.Extensions.Logging.*`
  package. No pipeline behaviour exists yet (ADR-0001 order: logging/tracing, validation,
  transaction/Outbox, outermost first).
- `Cotejo.Api` has no exception handler, no `AddProblemDetails`, and no `Result` -> ProblemDetails
  mapping. ADR-0002 already fixes the mapping table and places it in `Cotejo.Api`.

A set of tasks (structured logs, telemetry, error handling) needs one written convention so they do not
each invent names, levels and logging owners, and so the same exception is not logged twice.

## Decision

### 1. Libraries

- Stay on **Microsoft.Extensions.Logging (MEL) + OpenTelemetry .NET**. No Serilog, NLog or other
  logging framework. OTLP is the structured channel; the console logger stays the framework default.
- `System.Diagnostics.ActivitySource` and `System.Diagnostics.Metrics.Meter` (in-box on `net10.0`) are the
  only tracing/metrics APIs used by Cotejo code. No OpenTelemetry API package is referenced outside
  `Cotejo.ServiceDefaults`.

### 2. Logging API and levels

- Every log call in `src/` uses the **`[LoggerMessage]` source generator** (static partial or instance
  partial methods). Direct `logger.LogInformation(...)`-style calls and string interpolation in templates
  are not allowed. Enforcement (decided O4): analyzer rules CA1848, CA2254 and CA1727 at severity error for
  `src/` projects via `.editorconfig` (test projects excluded), checked by `dotnet build`, plus review.
- Templates use named PascalCase placeholders (`{RequestName}`), never positional or interpolated values.
- Levels:

  | Level | Use |
  |---|---|
  | Trace | Not used in committed code |
  | Debug | Diagnostic detail useful while developing (e.g. request started) |
  | Information | Normal, low-volume lifecycle events and request/command completion |
  | Warning | Unusual but handled situations (retry scheduled, dead-lettered message, degraded dependency) |
  | Error | An operation failed unexpectedly and nobody up the stack will log it (section 5) |
  | Critical | Process cannot continue (startup failure) |

- An expected business failure (`Result` with kind `Validation`, `NotFound`, `Conflict`) is **never**
  logged above Information.

### 3. Event ids

- Every `[LoggerMessage]` sets an explicit, unique `EventId` and keeps the generated `EventName` (method name).
- Ranges per project:

  | Project | Range |
  |---|---|
  | `Cotejo.Api` | 1000-1999 |
  | `Cotejo.Application` (shared kernel, behaviours) | 2000-2999 (modules: 2100-2199 Tenancy, 2200 Contracts, 2300 Ingestion, 2400 Ledger, 2500 Reconciliation, 2600 Closing, 2700 Insights, 2800 Audit) |
  | `Cotejo.Data` (incl. `Messaging`) | 3000-3999 |
  | `Cotejo.Cache` | 4000-4999 |
  | `Cotejo.Transport` | 5000-5999 |

- Each project keeps its ids in one place (a static class of constants, e.g. `ApiLogEvents`) so duplicates
  are visible in review. Existing Data log methods are retrofitted (follow-up task).

### 4. Standard log properties and scopes

Property names are fixed so queries work across the code base:

| Property | Meaning |
|---|---|
| `RequestName` | Mediator request type name (e.g. `CreateContract`) |
| `Module` | ADR-0006 module, lower-case (`ledger`) |
| `Outcome` | `success`, `failure`, `exception`, `cancelled` |
| `ErrorCode` | `Error.Code` |
| `ErrorKind` | `Error.Kind` |
| `ElapsedMilliseconds` | Duration, double |
| `EventId` / `EventType` / `ConsumerName` | Outbox (already used by ADR-0008 relay) |

- Standard scopes: the mediator behaviour opens a scope with `RequestName` (and `Module`); the outbox relay
  keeps its per-message scope. `TraceId`/`SpanId` are **not** added as scope values: they come from
  `Activity.Current` (OTLP log records carry them natively; the host's default `ActivityTrackingOptions`
  adds them to scopes for other providers).
- Scopes are exported (`IncludeScopes = true`), so scope values follow the sensitive-data rules of section 10.

### 5. Exception logging: single owner

**An exception is logged at Error exactly once, by the boundary that ends its propagation.** Code that
catches and rethrows, or lets it pass, does not log it at Error.

| Boundary | Owner that logs at Error |
|---|---|
| HTTP request | The global `IExceptionHandler` in `Cotejo.Api` |
| Outbox dispatch / relay tick | `PostgresOutboxRelay` / `OutboxRelayHostedService` (already do) |
| Any future `BackgroundService` | That service's loop |

Consequences for the mediator behaviour (section 7): on exception it marks the activity as failed,
records the exception on the activity (a trace event, not a log), logs the completion record with
`Outcome = exception` at **Information** without the exception object, and rethrows. No Error log there.

The framework's own `ExceptionHandlerMiddleware` log must not duplicate ours: on .NET 10 the middleware
suppresses its diagnostics when an `IExceptionHandler` returns `true` (**to verify** against 10.0.x; if not,
set `ExceptionHandlerOptions.SuppressDiagnosticsCallback`). A test asserts exactly one Error record.

A client-cancelled request (`OperationCanceledException` while `HttpContext.RequestAborted` is cancelled)
is not an error: logged at Debug, no 500, no Error status on the server span. The mediator behaviour applies
the same rule: an `OperationCanceledException` while the request's cancellation token is cancelled gives
`Outcome = cancelled`, span status `Unset`, no exception event, a Debug completion record (event
`RequestCancelled`), and is rethrown. An
`OperationCanceledException` without client abort (e.g. internal timeout) is an unexpected 500.

A failed `Result` of kind `Unexpected` is not an exception; it is logged at Error once, by the
`Result` -> ProblemDetails mapping in `Cotejo.Api` (section 9), with `ErrorCode` and `Error.Message`
(ADR-0002: "details only in logs").

### 6. ActivitySource and Meter names: naming and ownership

- Names are **`Cotejo.<Area>`**: `Cotejo.Application`, `Cotejo.Outbox` (exists), later e.g.
  `Cotejo.Cache`, `Cotejo.Transport`. The `ActivitySource` and the `Meter` of one area share the name.
- **The project that emits owns the name**, as a `public const string` in a static `<Area>Telemetry` class in
  that project (pattern of `OutboxTelemetry`): `ApplicationTelemetry` in
  `Cotejo.Application.Abstractions.Telemetry`; `OutboxTelemetry` in `Cotejo.Data.Messaging`.
- `Cotejo.ServiceDefaults` registers them **only by wildcard** (`AddSource("Cotejo.*")`, `AddMeter("Cotejo.*")`)
  and never references a Cotejo project (ADR-0004). Tests that need the names reference the owning project.
- `ActivitySource` instances are static (as `OutboxTelemetry`). Meters are created through `IMeterFactory`
  (DI), so tests get isolated meters; this needs `Microsoft.Extensions.Diagnostics.Abstractions` in the
  emitting project (section 11).

### 7. Mediator logging/tracing behaviour (`Cotejo.Application`)

- One open generic `IPipelineBehavior<TMessage, TResponse>` in `Cotejo.Application.Abstractions` (shared
  kernel), registered **outermost** through `options.PipelineBehaviors` in `AddApplication()`; it references no
  module namespace. Applies to requests/commands/queries; notifications are out of scope.
- Per request: one activity from `ActivitySource` `Cotejo.Application`, kind `Internal`, name = request type
  name (bounded). Tags: `cotejo.request.name`, `cotejo.module`, `cotejo.request.outcome`, and on failure
  `cotejo.error.code`, `cotejo.error.kind`, `error.type` (error code, or exception type full name).
- **Span status**: `Error` only for an exception or a failed `Result` of kind `Unexpected`. Failures of kind
  `Validation`, `NotFound`, `Conflict` leave the status `Unset` (outcome tag `failure`), in line with
  OpenTelemetry HTTP conventions that do not treat 4xx as server errors, so dashboards' error rate means
  "something broke". (Alternative: Error for every failed `Result`; rejected, see O3.)
- Logs: start at Debug, completion at Information with `RequestName`, `Outcome`, `ElapsedMilliseconds`, and
  `ErrorCode`/`ErrorKind` on failure. Never the request or response object, never `Error.Message`.
- A failed `Result` is detected by `response is Result` (`Result<T>` derives from `Result`, ADR-0002).

### 8. Metrics

- Meter `Cotejo.Application`: one histogram **`cotejo.application.request.duration`** (unit `s`, double),
  tags `cotejo.request.name`, `cotejo.module`, `cotejo.request.outcome`, `cotejo.error.kind`. The count comes
  from the histogram; no separate request counter.
  The behaviour records it once per request (success, failure or exception) through the singleton
  `ApplicationMetrics`, so all closed generics share one instrument. `cotejo.request.outcome` is `success`,
  `failure`, `exception` or `cancelled`. `cotejo.error.kind` is the `ErrorKind` name and is **only present on `failure`**;
  it is omitted on success, cancellation and exceptions (the outcome already says so, and the exception type is a
  span/log detail, not a metric tag). The Meter is created via `IMeterFactory`, which the host provides.
- Meter `Cotejo.Outbox` (name constant `OutboxTelemetry.MeterName`; instruments owned by the singleton
  `OutboxMetrics`, created from `IMeterFactory`, which the host provides through `AddMetrics()`). All counters are
  `long`, unit `{message}`, tag `messaging.destination.name` = event type name (and no other tag):
  - `cotejo.outbox.messages.published`: a message delivered to every handler and marked processed.
  - `cotejo.outbox.messages.failed`: one **failed delivery attempt** (a handler failed, or the type or payload
    was undeliverable). The attempt that dead-letters a message counts here too.
  - `cotejo.outbox.messages.dead_lettered`: a message dead-lettered (attempts reached `MaxAttempts`, or an
    unknown type or bad payload). So `failed` minus `dead_lettered` is the number of retries scheduled.
  - Counters are recorded inside the claim transaction, so a batch rolled back and re-run (at-least-once,
    ADR-0008) may count a message twice; they are throughput signals, not an exact ledger.
  - Observable gauge `cotejo.outbox.messages.pending` (`long`, unit `{message}`): the number of outbox rows that
    are neither processed nor dead-lettered (`processed_at IS NULL AND dead_at IS NULL`), **including messages
    waiting for their retry backoff**. It is **not** a live query: `PostgresOutboxRelay` makes one cheap
    `COUNT` after each batch it runs (the partial index `ix_outbox_messages_next_attempt_at` covers exactly these
    rows) and stores it with `Volatile.Write`; the gauge callback only does `Volatile.Read` and **never queries
    the database** (Aspire may collect every second, and a singleton callback has no DbContext scope). The value
    is as old as the last batch (at most one polling interval, ADR-0008), and the gauge reports nothing until the
    relay has counted once. With several Api instances each reports its own last count of the shared table,
    so aggregate it with `max`, not `sum`.
  - **Closed set of the event-type tag**: the value is the event name registered in `IntegrationEventRegistry`
    (a fixed list built at startup). A stored `type` the registry does not know, which can only come from a
    bad row, is tagged `unknown` instead of the stored text, so rows can never grow the series count.
- **Cardinality rule**: metric tags take values only from closed sets (type names, enum values, event names).
  Never ids, tenant ids, amounts, `Error.Code` or messages. `Error.Code` is allowed on spans and logs only.

### 9. Error contract at the API edge (RFC 9457)

- **No trace identifier reaches the client** (decided O1): no `traceId` extension in ProblemDetails, and no
  trace header on responses (`traceparent`, `traceresponse`, `X-Trace-Id` or similar). The framework adds a
  `traceId` extension by default, so `AddProblemDetails` has one `CustomizeProblemDetails` that **removes** it.
  The trace id is kept only in the structured logs and spans (OTel log records carry `TraceId`/`SpanId`), and the
  edge Error log for a request carries the route, status and `code`. A client report is matched to logs by
  time, route and `code`.
- Every error response is `application/problem+json`: unhandled exceptions (global `IExceptionHandler`), empty
  4xx/5xx bodies (`UseStatusCodePages`, e.g. unknown route 404), and failed `Result`s.
- `type` and `title` keep the framework defaults per status. Extension **`code`** carries `Error.Code`; for
  unhandled exceptions `code` is `unexpected`.
- `Result`/`Error` mapping follows ADR-0002 and lives **only in `Cotejo.Api`** (e.g. namespace
  `Cotejo.Api.Http`): `Validation` -> 400 `ValidationProblemDetails`, `NotFound` -> 404, `Conflict` -> 409,
  `Unexpected` -> 500 with a generic `detail`. Success: `Result<T>` -> 200 with the value, `Result` -> 204.
  It writes through `IProblemDetailsService`/`TypedResults` so the customization above applies.
  Not in `ServiceDefaults` (would need a Cotejo reference) and not in `Application` (no ASP.NET Core types there).
- Exception details (message, type, stack) never reach the client in any environment, Development included.

### 10. Trace correlation and sensitive data

- Incoming W3C `traceparent`/`tracestate`/`baggage` from external callers is **ignored at the Api edge** (decided
  O5): every inbound HTTP request starts a new root trace, so callers cannot choose or join our trace ids. The
  client value is not kept as a link or tag. Propagation inside the system (outbox, ADR-0008) is unchanged.
  The exact hook (custom `DistributedContextPropagator` for ASP.NET Core hosting, checked against the OTel
  ASP.NET Core instrumentation) is **to verify** by test; outgoing `HttpClient` propagation stays on.
- No response header carries a trace id (section 9).
- Never logged, traced, tagged or put in scopes: request/response bodies and serialized commands; secrets,
  tokens, `Authorization`/cookie headers, connection strings; personal or document identifiers (CPF/CNPJ,
  e-mail, names, bank accounts); SQL parameter values. `Error.Message` is written by our code and must not
  embed any of these; it is logged only by the edge for `Unexpected`.
- **Monetary amounts and tenant identifiers are sensitive** (decided O6): never in logs, scopes, span tags,
  metric tags or ProblemDetails.
- Mechanism (decided O7): **both layers**.
  1. Baseline: the **"never log payloads" rule** above, enforced by review and tests that assert a planted value
     is absent from logs, scopes, span tags and ProblemDetails. This is the only protection for traces and error
     responses, because redaction covers logs only.
  2. Logs: **`Microsoft.Extensions.Compliance.Redaction`** with a Cotejo data taxonomy: `Personal` (CPF/CNPJ,
     names, e-mail, bank accounts) and `Financial` (monetary amounts, tenant ids). The taxonomy and its
     attributes live in `Cotejo.Application.Abstractions.Telemetry`, which Application, Data and Api can all
     reference; Domain does not depend on the compliance packages. `ErasingRedactor` handles both categories
     in every environment, and `builder.Logging.EnableRedaction()` turns it on. A classified value may reach a
     `[LoggerMessage]` parameter only with its classification attribute.
  - `HmacRedactor` (keyed pseudonymization, experimental `EXTEXP0002`) is **deferred**. It is adopted for
    tenant ids only when grouping logs by tenant is needed, and needs a key-management decision.
- `EnableSensitiveDataLogging` / `EnableDetailedErrors` are never set outside Development. HTTP query strings
  are redacted and request headers are not captured by the instrumentation (OpenTelemetry instrumentation
  defaults, verified for 1.18.0 by test, task #71). No `EnrichWith*` callback is configured on the ASP.NET Core or
  HttpClient instrumentation, so no header is copied into a span.
- **No SQL concatenated with values** (task #71): every value reaches the database as a parameter, so Npgsql/EF
  span text (`db.query.text`) and the EF command log carry placeholders, never values. Use LINQ, or
  `FromSql`/`ExecuteSql` with interpolation (parameterised by EF), or explicit parameters. Never `FromSqlRaw` or
  `ExecuteSqlRaw` with a string built by concatenation or `string.Format`/`$""`. The
  `Microsoft.EntityFrameworkCore.Database.Command` category is Warning outside Development
  (`appsettings.json`; Information in `appsettings.Development.json`).
- Tests of this baseline (task #71) live in `Cotejo.Api.IntegrationTests/SensitiveDataTests.cs` (planted document
  number, amount and tenant id through the mediator behaviour and the error path; query-string redaction; Npgsql
  placeholders) and `Cotejo.Data.IntegrationTests/DependencyInjectionTests.cs` (EF switches off in Production).
  Any new telemetry or error-contract feature extends them.

### 11. New packages (all MIT, part of .NET / OpenTelemetry), pinned centrally

| Package | Projects | Why |
|---|---|---|
| `Microsoft.Extensions.Logging.Abstractions` 10.0.x | `Cotejo.Application` | `ILogger` and the `[LoggerMessage]` generator for the behaviour |
| `Microsoft.Extensions.Diagnostics.Abstractions` 10.0.x | `Cotejo.Application` (and `Cotejo.Data` if not already transitive) | `IMeterFactory` |
| `OpenTelemetry.Exporter.InMemory` 1.18.0 | test projects only | Verify the ServiceDefaults pipeline exports Cotejo meters/sources |
| `Microsoft.Extensions.Diagnostics.Testing` 10.x | test projects only (decided O8) | `FakeLogger`, `MetricCollector<T>` instead of hand-written test providers |
| `Microsoft.Extensions.Compliance.Abstractions` 10.x | `Cotejo.Application` | `DataClassification` and the classification attributes for the Cotejo taxonomy (decided O7) |
| `Microsoft.Extensions.Compliance.Redaction` 10.x | `Cotejo.Api` | `AddRedaction`, `ErasingRedactor` |
| `Microsoft.Extensions.Telemetry` 10.x | `Cotejo.Api` | `ILoggingBuilder.EnableRedaction()` |

None of them is an infrastructure package (ArchitectureTests `LayerGraph.InfrastructurePackages`).

## Alternatives considered

- **Serilog** (sinks, enrichers): mature, but a second logging pipeline next to OpenTelemetry; MEL + OTLP already
  gives structured, trace-correlated logs in the Aspire dashboard. Rejected.
- **Classic `logger.LogX(...)` extension calls**: less code, but boxing/allocation and free-form templates;
  `[LoggerMessage]` is already the convention in `Cotejo.Data`. Rejected.
- **Exception logged in the mediator behaviour and in the edge handler**: simple locally, duplicates every
  failure. Rejected for the single-owner rule (section 5).
- **Telemetry names in `ServiceDefaults`**: one place for names, but `ServiceDefaults` must not reference Cotejo
  projects and emitters would have to reference `ServiceDefaults`. Rejected; wildcard instead.
- **Static `Meter` instances**: simplest, but meters are process-global, so parallel tests see each other's
  measurements. Rejected for meters; kept for `ActivitySource` (filterable per activity).
- **Result -> ProblemDetails mapper in `Application`**: would pull ASP.NET Core into Application. Rejected (ADR-0002).
- **Span status Error for every failed `Result`**: inflates error rates with expected outcomes. Rejected (O3).
- **`traceId` in ProblemDetails or a response trace header**: easy client-to-log correlation, but exposes
  internal trace identifiers to callers. Rejected (O1).
- **Continuing an external caller's `traceparent`**: lets callers choose or join our trace ids. Rejected (O5).

## Consequences

- Follow-up tasks implement sections 5, 7, 8, 9, 10; QA checks the rules below on every PR:
  - no logging call outside `[LoggerMessage]`; explicit unique `EventId` in the project's range;
  - no Error log for an exception that is rethrown or for an expected `Result` failure;
  - ActivitySource/Meter names are constants in the emitting project, prefixed `Cotejo.`; ServiceDefaults
    references no Cotejo project;
  - no ASP.NET Core type in `Cotejo.Application`; the only `Error` -> ProblemDetails mapping is in `Cotejo.Api`;
  - metric tags only from closed sets;
  - no payload, header, secret, identifier or `Error.Message` (outside the edge `Unexpected` log) in logs, tags or scopes;
  - a classified value (CPF/CNPJ, name, e-mail, bank account, amount, tenant id) reaches a log parameter only with its
    classification attribute (`[Personal]` or `[Financial]`, or on a `[LogProperties]` object's properties);
  - no SQL built by concatenating values (`FromSqlRaw`/`ExecuteSqlRaw` with built strings); no customer data in `Error.Message`.
- `Cotejo.Data` log methods gain explicit `EventId`s (retrofit task).
- Completion logs at Information for every mediator request add volume; filtered by category if needed.

## Decided options (2026-12-05)

- **O1**: no trace id to clients, neither in ProblemDetails nor in a response header; trace id only in
  structured logs and spans.
- **O2**: moot (no `traceId` in responses).
- **O3**: (a) `Unset` for Validation/NotFound/Conflict, `Error` for Unexpected and exceptions.
- **O5**: (b) ignore incoming `traceparent` at the edge, without keeping the client value.
- **O6**: amounts and tenant ids are sensitive.
- **O8**: (a) `Microsoft.Extensions.Diagnostics.Testing` accepted in test projects.
- Information-level completion log per mediator request is kept by default.
- Exception details never reach the client, Development included.
- No production log backend is chosen now.
- **O4**: (a) CA1848, CA2254 and CA1727 as errors in `src/` via `.editorconfig`. This introduces lint config, so
  the devflow config "Lint/format" field is updated by the task that adds it.
- **O7**: both. The "never log payloads" rule plus tests stays as the baseline, and
  `Microsoft.Extensions.Compliance.Redaction` with the `Personal`/`Financial` taxonomy and `ErasingRedactor`
  covers logs. `HmacRedactor` is deferred.
- **O9**: (a) framework default simple console outside Development; OTLP is the structured channel.

All options are decided. Accepted by the human on 2026-12-05.
