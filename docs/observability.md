# Local observability

How to see logs, traces and metrics while developing, find a failed request, and add a log message or
span the right way. The rules come from [ADR-0010](adr/0010-logging-and-telemetry-conventions.md); the
outbox part from [ADR-0008](adr/0008-outbox-and-integration-events.md). Production backend setup is not
covered (none is chosen yet).

## 1. Run the AppHost and open the dashboard

Prerequisite: a container runtime (Docker or compatible), because the AppHost starts PostgreSQL, Redis and
RabbitMQ containers (`src/Cotejo.AppHost/AppHost.cs`).

```
dotnet run --project src/Cotejo.AppHost
```

The default `https` launch profile (`src/Cotejo.AppHost/Properties/launchSettings.json`) opens the Aspire
dashboard at `https://localhost:17070` (`http://localhost:15152` with the `http` profile). If the browser
asks for a login token, use the one printed in the console.

The **Resources** page lists `postgres` (with pgAdmin), `cotejo` (database), `cache` (Redis, with Redis
Insight), `messaging` (RabbitMQ, with the management plugin) and `api`. The `api` resource gets the OTLP
endpoint from the AppHost, so `Cotejo.ServiceDefaults` exports its telemetry to the dashboard
(`OTEL_EXPORTER_OTLP_ENDPOINT` in `src/Cotejo.ServiceDefaults/Extensions.cs`).

Send a request to see something: open the `api` endpoint from the Resources page (`/` returns
`Hello World!`, `/swagger` is the Swagger UI in Development).

## 2. Where to look

| You want | Dashboard page | What to select |
|---|---|---|
| Logs | **Structured** | Resource `api`. Each log record has its properties (for example `RequestName`, `Outcome`, `Route`, `Code`) as filterable fields. **Console** shows the plain console output instead. |
| Traces | **Traces** | Resource `api`. One trace per inbound HTTP request, with child spans. |
| Metrics | **Metrics** | Resource `api`, then a meter and an instrument (names in section 5). |

Health requests (`/health`, `/alive`) are not traced.

## 3. Find a failed request

The client never receives a trace id: ProblemDetails has no `traceId` and no response header carries one
(ADR-0010 section 9). You match a client report to the logs by **time, route and `code`**:

1. The client gives you the approximate time, the route and the `code` field of the
   `application/problem+json` body (for an unhandled exception it is `unexpected`).
2. In **Structured**, pick resource `api` and narrow the time range. Filter by level `Error`.
3. Find the record for that route and code. The two Error records the edge writes are:

   | EventId | Message | Properties |
   |---|---|---|
   | 1000 `UnhandledException` | `Unhandled exception on route {Route}: status {Status}, code {Code}` | `Route`, `Status`, `Code`, plus the exception |
   | 1001 `UnexpectedResult` | `Unexpected result: code {ErrorCode}, message {ErrorMessage}, trace {TraceId}` | `ErrorCode`, `ErrorMessage`, `TraceId` |

   (`src/Cotejo.Api/Http/UnhandledExceptionHandler.cs`, `ErrorHttpResult.cs`.) A failed 4xx `Result`
   (`Validation`, `NotFound`, `Conflict`) is not an Error log. Look for the Information record from the mediator
   behaviour instead: `Request {RequestName} in {Module} completed: failure ... ({ErrorCode}, {ErrorKind})`
   (EventId 2002).
4. Open the record's details. Every OTLP log record carries its `TraceId` and `SpanId`; the dashboard shows
   the trace link there. Follow it to the **Traces** page.
5. In the trace, the ASP.NET Core span is the root. Under it, a span named after the request type
   (source `Cotejo.Application`) has tags `cotejo.request.name`, `cotejo.module`, `cotejo.request.outcome`
   and, on failure, `cotejo.error.code`, `cotejo.error.kind`. An exception is recorded as an event on that
   span and the span status is `Error`. A request cancelled by its caller has outcome `cancelled`, no
   exception event and an `Unset` status, and is logged at Debug.

Note: at the time of writing the Api maps only `/`, health and documentation endpoints, so no route yet
produces a mediator request or a 500. These steps apply as soon as an endpoint sends a request through the
mediator or returns `result.ToHttpResult()`. Unexpected failures are logged once, by the edge; the mediator
behaviour logs at Information only, so one failure is never two Error records (ADR-0010 section 5).

## 4. Write a log message

Every log call in `src/` uses `[LoggerMessage]`. Direct `logger.LogInformation(...)` calls are build errors.

```csharp
internal sealed partial class UnhandledExceptionHandler(ILogger<UnhandledExceptionHandler> logger)
{
    [LoggerMessage(
        EventId = ApiLogEvents.UnhandledException,
        Level = LogLevel.Error,
        Message = "Unhandled exception on route {Route}: status {Status}, code {Code}")]
    private partial void LogUnhandledException(Exception exception, string route, int status, string code);
}
```

Rules:

- **Template**: a constant string with named PascalCase placeholders (`{Route}`), never `$""`, concatenation
  or `{0}`.
- **Analyzers** (errors in `src/` through `.editorconfig`, checked by `dotnet build`; test projects are
  excluded): `CA1848` (use the `[LoggerMessage]` delegates, not direct calls), `CA2254` (constant template),
  `CA1727` (PascalCase named placeholders).
- **EventId**: explicit and unique, declared as a constant in the project's own class, in the project's range:

  | Project | Range | Constants class |
  |---|---|---|
  | `Cotejo.Api` | 1000-1999 | `ApiLogEvents` (`src/Cotejo.Api/Http`) |
  | `Cotejo.Application` | 2000-2999 (2000-2099 shared kernel behaviours; modules 2100-2199 Tenancy, 2200 Contracts, 2300 Ingestion, 2400 Ledger, 2500 Reconciliation, 2600 Closing, 2700 Insights, 2800 Audit) | `ApplicationLogEvents` (`src/Cotejo.Application/Abstractions/Telemetry`) |
  | `Cotejo.Data` (incl. messaging) | 3000-3999 (messaging uses 3000-3099) | `DataLogEvents` (`src/Cotejo.Data`) |
  | `Cotejo.Cache` | 4000-4999 | none yet |
  | `Cotejo.Transport` | 5000-5999 | none yet |

- **Level**: Debug for developer detail, Information for lifecycle and request completion, Warning for
  handled oddities, Error only if you are the boundary that ends the exception's propagation. An expected
  business failure is never logged above Information. Do not log an exception you rethrow.
- **Standard property names** (ADR-0010 section 4): `RequestName`, `Module`, `Outcome`, `ErrorCode`,
  `ErrorKind`, `ElapsedMilliseconds`; outbox: `EventId`, `EventType`, `ConsumerName`.
- **Never log** request/response bodies, secrets, tokens, headers, connection strings or `Error.Message`
  (except the edge `Unexpected` log), or SQL built with values.

### Mark a classified value

CPF/CNPJ, names, e-mail, bank accounts are **Personal**; monetary amounts and tenant ids are **Financial**.
A classified value may reach a log parameter only with its attribute. The attributes live in
`Cotejo.Application.Abstractions.Telemetry` (`CotejoDataTaxonomy.cs`):

```csharp
[LoggerMessage(EventId = MyLogEvents.Registered, Level = LogLevel.Information, Message = "Registered {Document} for {Amount}")]
public static partial void Registered(ILogger logger, [Personal] string document, [Financial] string amount);
```

For an object, put `[LogProperties]` on the parameter and the attributes on its properties. The Api calls
`AddRedaction` with `ErasingRedactor` for both categories and `builder.Logging.EnableRedaction()`
(`src/Cotejo.Api/Program.cs`), so the value is erased in every environment. Redaction covers logs only: do
not put classified values in span tags, metric tags or scopes at all. See `RedactionTests.cs` and
`SensitiveDataTests.cs` in `test/Cotejo.Api.IntegrationTests` for working examples.

## 5. Add a span or a metric

Names are `Cotejo.<Area>`; the `ActivitySource` and the `Meter` of an area share the name. The emitting
project owns the name as a `public const string` in a static `<Area>Telemetry` class.
`Cotejo.ServiceDefaults` registers them by wildcard only (`AddSource("Cotejo.*")`, `AddMeter("Cotejo.*")`), so a
new `Cotejo.*` source or meter shows up in the dashboard without touching ServiceDefaults.

| Area | ActivitySource / Meter | Owner |
|---|---|---|
| Application | `Cotejo.Application` | `ApplicationTelemetry` |
| Outbox | `Cotejo.Outbox` | `OutboxTelemetry` |

Instruments in use:

| Instrument | Type | Tags |
|---|---|---|
| `cotejo.application.request.duration` (unit `s`) | histogram | `cotejo.request.name`, `cotejo.module`, `cotejo.request.outcome`, `cotejo.error.kind` (failures only) |
| `cotejo.outbox.messages.published`, `.failed`, `.dead_lettered` | counters (`{message}`) | `messaging.destination.name` |
| `cotejo.outbox.messages.pending` | observable gauge (`{message}`) | none |

How to add your own:

- **Span**: use a static `ActivitySource` with the area's name constant. Request spans already come from
  `LoggingTracingBehavior` (`src/Cotejo.Application/Abstractions/Behaviors`), so handlers need no manual span
  for the request itself. Do not tag classified values, ids of tenants, bodies or `Error.Message`.
- **Meter**: create it from `IMeterFactory` (DI), not a static `Meter`. Tag values come from closed sets only
  (type names, enum values, event names), never ids, amounts or `Error.Code`; `Error.Code` is allowed on spans
  and logs.
- The outbox gauge is as old as the last relay batch and is empty until the relay has counted once. The relay
  runs only when `Outbox:Relay:Enabled` is true (`Cotejo.Api/appsettings*.json`, ADR-0008).
- Inbound `traceparent` headers are ignored at the Api edge, so every request starts a new trace.
