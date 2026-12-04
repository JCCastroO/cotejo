# 0007. Architecture-test library

- Status: Accepted
- Date: 2026-12-04
- Deciders: João Carlos de Castro Oliveira
- Accepted on: 2026-12-04 by João Carlos de Castro Oliveira

## Context

ADR-0006 chose namespace slices inside the existing layer projects for the eight modules. The
compiler does not protect those boundaries: every module of `Cotejo.Application` lives in one
assembly, so `Cotejo.Application.Ledger` can use `Cotejo.Application.Reconciliation` without any
`ProjectReference`. ADR-0006 (Consequences) requires architecture tests in
`Cotejo.ArchitectureTests` asserting that:

- the shared kernel (`Cotejo.Domain.Results`, `Cotejo.Domain.Abstractions`,
  `Cotejo.Application.Abstractions`) references no module namespace;
- a module references another module only through `Cotejo.Application.<Module>.IntegrationEvents`,
  and only along the edges of the ADR-0006 matrix;
- Ledger never references Reconciliation.

These are **type-level dependencies between namespaces within one assembly**, and they often exist
only inside method bodies (a `new`, a static call, a local variable, a generic argument). They are
visible only by reading IL. `Assembly.GetReferencedAssemblies()` cannot see them: it lists
assemblies, not namespaces, and every module shares the assembly.

The product's technical spec names NetArchTest for the dependency rule. ADR-0004 (Consequences)
says an architecture-test library needs its own ADR. The test-project rule of ADR-0004 (a test
project references only the project under test) does not fit an architecture-test project that has
to see every `src/` project; ADR-0006 already amended it (see "Test-project reference rule" below).

The test framework is xUnit v2: every test project uses `xunit` 2.9.3 and
`xunit.runner.visualstudio` 3.1.5 on `net10.0` (`Directory.Packages.props`).

## Criteria

All facts were checked on nuget.org (registration API and catalog entries) and the GitHub API on
**2026-12-04**. "Last release" is the latest listed stable version.

| Option | Licence | Last release / repository activity | `net10.0` support | xUnit v2 (2.9.3) compatibility | Within-assembly namespace dependencies (IL / method body) | Migration cost later | Layer allowed to reference it |
|---|---|---|---|---|---|---|---|
| `NetArchTest.Rules` | No licence metadata in the package (neither expression nor URL); GitHub repo `BenMorris/NetArchTest` is MIT | 1.3.2, published 2021-05-23 (no release since). Last commit on the default branch 2023-07-03, last push 2024-07-29; 25 open issues; the most recently updated open issues (2025-09, 2026-05) are still open (replies not inspected). **Considered unmaintained** | Only `netstandard2.0` (depends on `Mono.Cecil` >= 0.11.3); no `net10.0` asset and no newer release to fix issues with newer IL. Not tested here | Framework-agnostic (returns a result object; no xUnit dependency), so no conflict with 2.9.3 | Yes, reads IL with Mono.Cecil (`HaveDependencyOn`, `ResideInNamespace`) | Low-medium: confined to `Cotejo.ArchitectureTests`; same fluent API as the eNhanced edition | `Cotejo.ArchitectureTests` only |
| `NetArchTest.eNhancedEdition` | MIT (package expression and repo `NeVeSpl/NetArchTest.eNhancedEdition`) | 1.4.5, published 2025-06-04; previous 1.4.4 2025-02-19. Last commit 2025-06-04; 5 open issues, the three most recently updated (2026-05, 2026-09) still open; personal repository, 52 stars. **Low activity for 18 months** | Only `netstandard2.0` (depends on `Mono.Cecil` >= 0.11.6). **Verified**: restored and run on `net10.0` in a throwaway project | Framework-agnostic (result object, no xUnit dependency). **Verified** together with `xunit` 2.9.3, 0 warnings | Yes. **Verified**: detected a dependency from namespace A to namespace B of the same assembly that exists only inside a method body | Low-medium: confined to `Cotejo.ArchitectureTests`; keeps the NetArchTest API named in the spec | `Cotejo.ArchitectureTests` only |
| `TngTech.ArchUnitNET` + `TngTech.ArchUnitNET.xUnit` | Apache-2.0 (both packages; repo `TNG/ArchUnitNET`). Transitive dependencies all MIT: `Mono.Cecil` 0.11.6, `CycleDetection` 2.0.0, `JetBrains.Annotations` 2026.2.0, `Newtonsoft.Json` 13.0.4, `System.ValueTuple` 4.6.2 | 0.13.5, published 2026-10-26 (both packages); releases 0.13.2 (2026-01), 0.13.3 (2026-03), 0.13.4 (2026-08), 0.13.5 (2026-10). Last commit 2026-11-27, last push 2026-12-04; 36 open issues, issues updated on 2026-12-04. **Actively maintained**. Still a `0.x` version line (minor versions may break the API) | `netstandard2.0` and `net462` assets. **Verified**: restored and run on `net10.0`; also loaded the real `Cotejo.*.dll` assemblies built from this repo | `TngTech.ArchUnitNET.xUnit` depends on `xunit.assert` >= 2.4.1, which resolves to the 2.9.3 already brought by `xunit`. **Verified** with `xunit` 2.9.3 and `xunit.runner.visualstudio` 3.1.5: 0 warnings, no vulnerable packages, `rule.Check(architecture)` fails the test. A separate `TngTech.ArchUnitNET.xUnitV3` 0.13.5 exists for a later move to xUnit v3 | Yes. **Verified**: `Types().That().ResideInNamespace(A).Should().NotDependOnAny(Types().That().ResideInNamespace(B))` detected the same method-body-only dependency | Low-medium: confined to `Cotejo.ArchitectureTests`; different API from NetArchTest | `Cotejo.ArchitectureTests` only |
| Plain reflection (no package) | n/a (part of .NET) | n/a | Yes | Yes | **No** in practice: `GetReferencedAssemblies()` sees assemblies only; `Type`/`MethodInfo` reflection sees signatures, fields and attributes but not method bodies. Reading bodies needs `MethodBody.GetILAsByteArray()` plus a hand-written IL decoder and token resolution, i.e. writing a small Cecil | None | Any test project |

Notes:

- The NuGet registration index of `TngTech.ArchUnitNET` also contains an **unlisted** entry
  `2.1.0-draft` with a placeholder publish date (1900-01-01). It is not a release and is ignored;
  central pinning (below) prevents it from being picked up.
- On `net10.0` the `System.Net.Http` and `System.Text.RegularExpressions` dependencies declared by
  `TngTech.ArchUnitNET.xUnit` for `netstandard2.0` are pruned by NuGet (provided by the framework)
  and do not appear in the resolved graph.
- Verification project (throwaway, outside the repository): one `net10.0` xUnit 2.9.3 project with
  two namespaces in the same assembly where `Probe.Ledger.LedgerService.Run()` creates a
  `Probe.Reconciliation.Engine` only inside its body. Both ArchUnitNET and NetArchTest.eNhancedEdition
  reported the violation. `NetArchTest.Rules` was not restored, because it is unmaintained and
  rejected on that ground alone.

## Decision

**Decision (accepted): `TngTech.ArchUnitNET.xUnit` 0.13.5 (Apache-2.0), which brings
`TngTech.ArchUnitNET` 0.13.5.**

Reasons:

- It is the only maintained option: regular releases through 2026 (latest 2026-10-26), last commit 2026-11-27 and issues updated on the check date.
  `NetArchTest.Rules` has had no release since 2021, and the eNhanced edition has had no commit
  since 2025-06.
- It reads IL (Mono.Cecil), so it sees dependencies between namespaces of the same assembly,
  including those inside method bodies, which namespace-slice modules (ADR-0006) require.
- It has a dedicated xUnit v2 integration that resolves cleanly with `xunit` 2.9.3 on `net10.0`,
  and a sibling package (`TngTech.ArchUnitNET.xUnitV3`) for when the test projects move to xUnit v3.
- Its rule model (types, namespaces, `NotDependOnAny`, slices, cycle checks) maps directly to the
  ADR-0006 rules (shared kernel, module matrix, Ledger -> Reconciliation).
- Apache-2.0 with MIT-only transitive dependencies: free for commercial use.

This deviates from the product spec, which names NetArchTest: `NetArchTest.Rules` is unmaintained,
and its fork lives in a personal repository with no commit for 18 months. If the human prefers the
NetArchTest API, `NetArchTest.eNhancedEdition` 1.4.5 (MIT) is the fallback; it passed the same
verification. The human accepted ArchUnitNET on 2026-12-04, so the fallback is not used.

### Package and pinning

- Package ID: `TngTech.ArchUnitNET.xUnit`, version **0.13.5**, pinned in the `Testing` ItemGroup of
  `Directory.Packages.props` (central package management).
- `TngTech.ArchUnitNET` 0.13.5 comes in transitively (the xUnit package requires `>= 0.13.5`, and
  NuGet resolves the lowest applicable version). A version bump moves both packages together.
- Referenced **only** by `Cotejo.ArchitectureTests` (a future project under `test/`, in the
  `Tests/` solution folder). No project under `src/` and no other test project references it.

### What the library checks, and what it does not

- **Type-level rules (library)**: dependencies between namespaces within and across assemblies,
  i.e. the ADR-0006 module rules (shared kernel references no module; a module references another
  only through `IntegrationEvents` and only along matrix edges; Ledger never references
  Reconciliation) and any namespace-based layer rule.
- **csproj-level rules (no library)**: the `ProjectReference` graph of ADR-0004 and the
  `PackageReference` restrictions of ADR-0003, ADR-0004 (rules 2 and 3), ADR-0005 and this ADR are
  checked by **parsing the `.csproj` files with `System.Xml.Linq`** (and `Directory.Packages.props`
  when versions matter). They are not checked with the library nor with
  `Assembly.GetReferencedAssemblies()`: the compiler drops an assembly reference that no code uses,
  so a forbidden `ProjectReference` or `PackageReference` without usages would not appear in the
  compiled assembly. The csproj file is the source of truth for that graph.

Writing the tests is a separate task.

### Test-project reference rule

ADR-0006 already amended the ADR-0004 test-project row (see "Amendment (ADR-0006)", item 2, in
`docs/adr/0004-project-reference-graph.md`): `Cotejo.ArchitectureTests` may reference every project
under `src/` except `Cotejo.AppHost`. This ADR does not change that amendment; it only adds that
`Cotejo.ArchitectureTests` is the one project allowed to reference the architecture-test library.

## Alternatives considered

- **`NetArchTest.Rules`**: the library named by the spec and the best-known API, but no release
  since 2021-05-23, no commit since 2023-07-03 and recent issues still open; it targets only
  `netstandard2.0` with no one to fix problems with newer compilers. Rejected as unmaintained.
- **`NetArchTest.eNhancedEdition`**: MIT, keeps the NetArchTest API, framework-agnostic and verified
  on `net10.0` with xUnit 2.9.3 and for method-body dependencies. Rejected as the default only
  because of maintenance risk (personal repository, last release 2025-06-04, open issues without
  activity). Kept as the fallback.
- **Plain reflection**: no dependency, but cannot see method-body dependencies without a hand-written
  IL reader, which is what the libraries already provide. Enough for csproj-level rules only if
  combined with csproj parsing, which does not need reflection at all.

## Consequences

- `TngTech.ArchUnitNET.xUnit` 0.13.5 is pinned centrally now; nothing references it until the task
  that creates `Cotejo.ArchitectureTests`.
- QA rejects a reference to `TngTech.ArchUnitNET*`, `NetArchTest*` or any other architecture-test
  library outside `Cotejo.ArchitectureTests`.
- The library is on a `0.x` line: upgrades may change the fluent API. Bumps are deliberate (central
  pin) and must keep `TngTech.ArchUnitNET` and `TngTech.ArchUnitNET.xUnit` on the same version.
- Moving the test projects to xUnit v3 later means swapping to `TngTech.ArchUnitNET.xUnitV3`; the
  rules themselves do not change.
- csproj-graph tests depend on the repository layout (`src/`, `test/`); the test project locates the
  repository root at run time (e.g. by walking up to `Cotejo.slnx`).
- Until the architecture tests land, QA keeps checking the ADR-0004 and ADR-0006 rules on every PR.

## Open questions

None. Resolved at acceptance (2026-12-04): ArchUnitNET is accepted over the
`NetArchTest.eNhancedEdition` fallback, despite the spec naming NetArchTest.
