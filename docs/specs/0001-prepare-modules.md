# 0001. Prepare Modules Spec

- Date: 2026-12-03
- Deciders: João Carlos de Castro Oliveira

## Context

Even though we're using the Clean Architecture, we should configure the repository like a modular monolith.
The modules which must be configured are:

- Module: tenancy
- Responsibility: organization, mirrored keycloak users, SaaS signature
- Aggregated: Tenant, Tenantuser

- Module: contracts
- Responsibility: Acquirer's Account, Versioned Fee Table, Deadlines, Anticipation, Tolerances
- Aggregated: acquireraccount, feeschedule

- Module: ingestion
- Responsibility: webhooks, files, inbox, parsing, report
- Aggregated: InboxMessage, FileImport

- Module: ledger
- Responsibility: The three normalized pathways
- Aggregated: Charge, GatewayTransaction, SettlementBatch

- Module: reconciliation
- Responsibility: engine, links, divergences, executions
- Aggregated: reconciliationrun, matchlink, divergence

- Module: closing
- Responsibility: periods, snapshots, adjustment throws
- Aggregated: period, periodsnapshot

- Module: insights
- Responsibility: Panel reading projections
- Aggregated: read models

- Module: audit
- Responsibility: Immutable Trail
- Aggregated: auditentry

Modules speak for domain events in Outbox, never by direct calling between handlers. For example: Ledger don't know that Reconciliation exists.
