# Modules

Cotejo is a modular monolith (spec [0001](specs/0001-prepare-modules.md)). The layout of the
modules inside the Clean Architecture layers is decided in
[ADR-0006](adr/0006-modular-monolith-layout.md); this page is a summary, the ADR is the source of
truth. For logs, traces and metrics while developing, see [observability](observability.md).

Tenant identity (Keycloak realm, token contract, roles, machine clients) is decided in
[ADR-0011](adr/0011-keycloak-tenant-model-and-token-contract.md); self-service API credentials in
[ADR-0013](adr/0013-self-service-api-credentials.md) (see [API credentials](api-credentials.md), including the revocation window); tenant onboarding by back-office systems and the
platform principal in [ADR-0014](adr/0014-tenant-onboarding-and-platform-principal.md). To start Keycloak, get a
token and call the Api locally, see [local authentication](authentication.md).

## Modules

| Module | Responsibility | Future aggregates |
|---|---|---|
| Tenancy | Organization, mirrored Keycloak users, SaaS subscription | Tenant, TenantUser |
| Contracts | Acquirer account, versioned fee table, deadlines, anticipation, tolerances | AcquirerAccount, FeeSchedule |
| Ingestion | Webhooks, files, inbox, parsing, report | InboxMessage, FileImport |
| Ledger | The three normalized pathways | Charge, GatewayTransaction, SettlementBatch |
| Reconciliation | Engine, links, divergences, runs | ReconciliationRun, MatchLink, Divergence |
| Closing | Periods, snapshots, adjustment entries | Period, PeriodSnapshot |
| Insights | Dashboard read projections | Read models |
| Audit | Immutable trail | AuditEntry |

No aggregate exists yet; each module is only a skeleton.

## Where a module lives

Each module `<Module>` has one root namespace (and folder) per layer, each anchored by a public
`<Module>Module` type:

| Layer | Namespace | Registration |
|---|---|---|
| Domain | `Cotejo.Domain.<Module>` | none |
| Application | `Cotejo.Application.<Module>` | `<Module>Module.Add<Module>(IServiceCollection)`, called from `AddApplication()` |
| Data | `Cotejo.Data.<Module>` | `<Module>Module.Add<Module>Data(IServiceCollection)`, called from `AddData()` |

`Program.cs` registers nothing per module. Per-module registrations never call `AddMediator`: the
single call in `AddApplication()` covers every handler in the Application assembly (ADR-0001).

## Module catalogue

Every registration adds a `ModuleDescriptor(Name, Layer)` singleton
(`Cotejo.Application.Modules`, with `Layer` one of `ModuleLayer.Application` / `ModuleLayer.Data`).
The catalogue is the `IEnumerable<ModuleDescriptor>` resolved from DI; there is no hard-coded list.

## Dependency matrix

Copied from [ADR-0006, section 4](adr/0006-modular-monolith-layout.md#4-module-dependency-matrix).
Consumer <- producers whose integration events (`Cotejo.Application.<Producer>.IntegrationEvents`)
it may handle. Any edge not listed is forbidden.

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

No module namespace references another module's namespace except through that module's
`IntegrationEvents` namespace and along an edge of this matrix.
