# 0002. Result type for expected failures and mapping to ProblemDetails

- Status: Accepted
- Date: 2026-12-03
- Deciders: João Carlos de Castro Oliveira
- Accepted on: 2026-12-03 by João Carlos de Castro Oliveira

## Context

`.devflow/config.md` lists `Result<T>` under "Patterns to use" and sets error handling to
"`Result<T>` inside, `ProblemDetails` at the API edge". The original request named
"OperationResult", which is ambiguous: it could mean a NuGet package with that (or a similar) name,
or our own `Result<T>` type. Several NuGet packages have similar names, so the exact one must be
identified before it could be considered.

Requirements:

- `Error` carries a code, a message and a kind. Kinds: `Validation`, `NotFound`, `Conflict`,
  `Unexpected`, `Unavailable` (added by amendment 1). Each kind maps 1:1 to a ProblemDetails status at the API edge.
- A non-generic `Result` for commands that return no value, and `Result<T>` for values.
- No exceptions for control flow; exceptions remain for truly unexpected faults.
- Placement: if Domain methods (aggregates, value-object factories) return `Result`, the type must
  live in `Cotejo.Domain`. ADR-0004 rule 2 says Domain takes no package references unless an ADR
  explicitly accepts one. A new `SharedKernel` project would change the solution layout in the
  config.

## Criteria

| Option | Licence for commercial use (financial product) and cost | Maintained / supports net10 | Cost to migrate away later | Layer allowed to reference it |
|---|---|---|---|---|
| NuGet "OperationResult" (exact package ID unknown) | **to verify** (package ID, licence, owner) | **to verify** (last release date, download count, target frameworks) | High: result types spread through every handler and aggregate | Would need to be `Domain` (breaks "Domain has no packages" unless accepted here) |
| FluentResults | MIT, free (**to verify** current licence) | Maintained (**to verify** net10) | High (same reason); its `IError`/reasons model is richer than we need and has no built-in error kind | `Domain` if Domain returns results (needs an exception to ADR-0004 rule 2) |
| ErrorOr | MIT, free (**to verify**) | Maintained (**to verify** net10) | High; it has `ErrorType` (Validation, NotFound, Conflict, Unexpected, ...) that matches our kinds well | Same as above |
| Ardalis.Result | MIT, free (**to verify**) | Maintained (**to verify** net10) | High; status-based model with an optional ASP.NET Core mapping package | Same as above |
| Own type | Our code, no cost | Ours; net10 by definition | Low: small, we control it | `Domain` (no package, ADR-0004 respected) |

## Decision

**Decision (accepted): write our own `Result` / `Result<T>` / `Error` types
in `Cotejo.Domain`.**

Sketch (final shape decided in the implementing task):

- `enum ErrorKind { Validation, NotFound, Conflict, Unexpected, Unavailable }`
- `sealed record Error(string Code, string Message, ErrorKind Kind)` with factory helpers
  (`Error.Validation(code, message)`, etc.). Validation errors may carry per-field details.
- `Result` (non-generic, for commands): `IsSuccess`, `Error`; `Result.Success()`,
  `Result.Failure(error)`.
- `Result<T>`: adds `Value` (only valid on success) and implicit conversions from `T` and `Error`.
- Namespace in `Cotejo.Domain` (e.g. `Cotejo.Domain.Abstractions` or `Cotejo.Domain.Results`, to be
  decided by the implementing task).

Placement: `Cotejo.Domain`, because Domain methods return results. No new `SharedKernel` project
(no layout change to the config); no NuGet package in Domain, so ADR-0004 rule 2 is respected.

Mapping at the API edge (in `Cotejo.Api` only, one shared extension, e.g. `result.ToProblem()`):

| `ErrorKind` | HTTP status | ProblemDetails |
|---|---|---|
| `Validation` | 400 Bad Request | `ValidationProblemDetails` with field errors |
| `NotFound` | 404 Not Found | `ProblemDetails` |
| `Conflict` | 409 Conflict | `ProblemDetails` |
| `Unexpected` | 500 Internal Server Error | `ProblemDetails`, message not leaked to clients; details only in logs |
| `Unavailable` | 503 Service Unavailable | `ProblemDetails` with a `Retry-After` header; the message is generic and never carries a dependency's response body (amendment 1) |

`Error.Code` goes into a ProblemDetails extension (e.g. `code`), `Error.Message` into `detail`
(except `Unexpected`), and the trace id into `traceId`.

Accepted on: 2026-12-03 by João Carlos de Castro Oliveira — option chosen: own `Result` / `Result<T>` / `Error` types in `Cotejo.Domain`.

## Implementation notes

Added by task CU-wdx6zfcya5 (does not change the decision above).

- Namespace `Cotejo.Domain.Results`, folder `src/Cotejo.Domain/Results/`.
- Reading `Result<T>.Value` on a failure throws `InvalidOperationException` (runtime guard,
  documented in XML docs). It signals a programming error, not control flow.
- Reading `Error` on a success also throws `InvalidOperationException`, so `Error` stays
  non-nullable. Creating a failure with a null error throws `ArgumentNullException`.
- `Result<T>` derives from `Result`, so a typed result can be passed where a `Result` is expected.
- Not added yet: per-field validation details, `Match`/`Map` helpers. Add them with tests when a
  caller needs them.

## Amendment 1: `ErrorKind.Unavailable` (2026-12-07, ADR-0013 section 3, issue #131)

- `ErrorKind` gains `Unavailable`, mapped to **503 Service Unavailable**. It means a dependency (today the identity
  provider) could not be reached or its outcome is unknown: timeouts, connection failures, 5xx, or a create whose
  outcome stays unknown.
- The ProblemDetails carries the failure's `code` (e.g. `identity.unavailable`) and a `Retry-After` header (30 seconds).
  The response never includes the dependency's response body.
- A dependency answer Cotejo did not expect (an unexpected 4xx) is not `Unavailable`: it is `Unexpected` (500).
  There is no 502.
- `ErrorHttpResult` in `Cotejo.Api` owns the mapping and the header; the kind is not logged at Error (only
  `Unexpected` is).

## Alternatives considered

- **NuGet "OperationResult"**: identity not confirmed (see Open questions); cannot be assessed
  without verifying the exact package. Would also require accepting a package in Domain.
- **FluentResults**: popular, flexible; heavier model, no native error kind; package in Domain.
- **ErrorOr**: closest match to our error kinds; still a package in Domain and its non-generic
  story uses `ErrorOr<Success>` rather than a plain `Result`.
- **Ardalis.Result**: good ASP.NET Core integration; status model larger than needed; package in
  Domain.
- **Own type in `Application`** instead of `Domain`: would force Domain to throw exceptions for
  invariant violations, contradicting "no exceptions for control flow".
- **Own type in a new `SharedKernel` project**: clean separation, but changes the config layout
  and adds a project for ~100 lines of code; not worth it now.

## Consequences

- `Cotejo.Domain` gains the result types; still zero package references.
- `Cotejo.Application` handlers return `Result` / `Result<T>`; mediator pipeline behaviours
  (ADR-0001) can short-circuit with `Error.Validation(...)` instead of throwing.
- FluentValidation failures (ADR-0005) are converted to `Validation` errors in the validation
  behaviour.
- `Cotejo.Api` owns the only `Error` -> ProblemDetails mapping; endpoints never build
  ProblemDetails by hand.
- We maintain the type and its tests (`Cotejo.Domain.UnitTests`).
- If a NuGet package is chosen instead, this ADR must explicitly accept it in Domain (exception to
  ADR-0004 rule 2) and record the exact package ID and pinned version.

## Open questions (human to resolve before acceptance)

- Which option is chosen.
- If "OperationResult" was meant as a NuGet package: the exact package ID, owner, licence, last
  release date, download count and target frameworks must be verified on nuget.org (several
  packages have similar names; none were verified while writing this ADR, which was done offline).
- Licences and net10 support of FluentResults, ErrorOr and Ardalis.Result are recalled, not
  verified on nuget.org; confirm if any of them is chosen.
