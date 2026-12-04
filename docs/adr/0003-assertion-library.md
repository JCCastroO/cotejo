# 0003. Assertion library for tests

- Status: Accepted
- Date: 2026-12-03
- Deciders: João Carlos de Castro Oliveira
- Accepted on: 2026-12-03 by João Carlos de Castro Oliveira

## Context

The test framework is xUnit (`.devflow/config.md`). FluentAssertions was requested, but since v8 it
is published under a commercial licence (Xceed). Cotejo is a commercial financial product, so
using v8+ requires a paid licence. The last Apache-2.0 line is 7.x.

The assertion library is referenced only by test projects under `test/`; it never ships in
production assemblies.

## Criteria

| Option | Licence for commercial use (financial product) and cost | Maintained / supports net10 | Cost to migrate away later | Layer allowed to reference it |
|---|---|---|---|---|
| FluentAssertions 8+ | Commercial (Xceed); paid per developer for commercial use. Price/tiers **to verify** | Maintained; net10 **to verify** | Medium: assertions appear in every test | Test projects only |
| FluentAssertions 7.x (pinned) | Apache-2.0, free | Frozen line (fixes on 7.x **to verify**); runs on net10 **to verify** | Low to AwesomeAssertions (same API), medium otherwise | Test projects only |
| AwesomeAssertions | Apache-2.0, free (community fork of FluentAssertions 7) | Maintained by the community; net10 **to verify** | Low: same API as FA7, mostly a namespace/package swap | Test projects only |
| Shouldly | Open source (BSD-style, exact licence **to verify**), free | Maintained; net10 **to verify** | Medium: different API (`x.ShouldBe(y)`) | Test projects only |
| Plain xUnit `Assert` | Apache-2.0 (part of xUnit), free, already referenced | Maintained with xUnit | None | Test projects only |

## Decision

**Decision (accepted): AwesomeAssertions (Apache-2.0).**

Reasons:

- Free for commercial use; no licence key or per-seat cost.
- Same fluent API as FluentAssertions 7, which the team already asked for; readable failure
  messages, rich object-graph comparison (`BeEquivalentTo`) useful for reconciliation results.
- Actively maintained, unlike a pinned FluentAssertions 7.x.

Plain xUnit `Assert` remains allowed in any test (no rule forbids it), but new tests should prefer
the chosen library for consistency.

Exact package ID and version to pin are **to verify** on nuget.org by the installing task and
recorded here when Accepted.

Accepted on: 2026-12-03 by João Carlos de Castro Oliveira — option chosen: AwesomeAssertions (Apache-2.0).

## Alternatives considered

- **FluentAssertions 8+ (commercial)**: maintained original; licence cost not justified for test
  assertions when an Apache-2.0 fork with the same API exists.
- **FluentAssertions 7.x pinned**: free and identical API; frozen, and there is a risk of an
  accidental upgrade to 8.x pulling in the commercial licence (mitigable with central version
  pinning, but still a trap).
- **Shouldly**: free, good messages; different API from what was requested.
- **Plain xUnit `Assert`**: zero dependency; weaker on collection/object-graph comparison and
  failure messages, which matter for money/reconciliation tests.

## Consequences

- Only projects under `test/` reference the assertion library; QA rejects any reference from
  `src/`.
- Version is pinned centrally once the follow-up install task lands (to avoid drift).
- If FluentAssertions 7.x is chosen instead, the pin must block 8.x explicitly, and upgrading
  requires a new ADR.
- If FluentAssertions 8+ is chosen, the licence must be purchased and any licence key kept out of
  the repository.

## Open questions (human to resolve before acceptance)

- Which option is chosen.
- Exact package ID/version and net10 support of the chosen library, verified on nuget.org.
- Shouldly's exact licence, if Shouldly is chosen.

## Implementation notes

Added by task CU-wdx6zfcya9 (does not change the decision above).

- `AwesomeAssertions` 9.6.0 (published 2026-08-20), checked on nuget.org on 2026-12-04 (latest
  stable), Apache-2.0. Targets `net8.0`, `net6.0`, `netstandard2.0/2.1` and `net47`, so it runs on
  `net10.0`; no dependencies on `net8.0`.
- Version pinned in `Directory.Packages.props`. Referenced by the two unit test projects and the
  four integration test projects under `test/`, each with a global `using AwesomeAssertions;`.
  No project under `src/` references it, and `FluentAssertions` is not referenced anywhere.
- `dotnet restore` shows no licence warnings; net10 support confirmed by building and testing the
  solution on `net10.0`.
