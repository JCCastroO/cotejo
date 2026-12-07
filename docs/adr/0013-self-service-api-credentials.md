# 0013. Self-service API credentials: Identity adapter, lifecycle and audit

- Status: **Accepted** (2026-12-07, João Carlos de Castro Oliveira); `.devflow/config.md` updated for `Cotejo.Identity`
- Date: 2026-12-07
- Deciders: João Carlos de Castro Oliveira (pending)
- Number note: 0012 is reserved for the tenant context and EF Core isolation guard (issue #117).

## Context

ADR-0011 (with its Amendment 1) fixes the token contract and machine clients. It covers:

- one Keycloak confidential client per credential, `cotejo-int-<random>`;
- hardcoded `tenant_id`, `principal_type = service` and `integration` mappers;
- a provisioner client `cotejo-provisioner` limited to `view-clients` and `manage-clients`;
- self-service only for `user` principals with the `tenant-admin` role;
- immediate rotation, revocation by deleting the client, and live tokens kept until `exp` (at most 300 s).

Tenants create, list, rotate and revoke these credentials through Cotejo endpoints (`/api/v1/api-credentials`).
This needs:

- an adapter to the Keycloak Admin REST API;
- a place for that adapter in the layers;
- error mapping for an unavailable identity provider;
- a per-tenant limit;
- rules for the label;
- an audit trail of every lifecycle operation, including failures.

Constraints:

- **Layers.** ADR-0004 fixes the project graph, with infrastructure in `Data`, `Cache` and `Transport`. In
  `.devflow/config.md`, `Transport` is the message broker. ADR-0006: ports live in Application, infrastructure
  implements them, modules talk only through integration events, and `Audit` may consume `Tenancy`'s events.
- **Outbox.** ADR-0008: the outbox is written in the same transaction as the business change.
- **Errors.** ADR-0002: `ErrorKind` is `Validation`, `NotFound`, `Conflict` or `Unexpected`.
- **Telemetry.** ADR-0010: secrets, tokens and identifiers are never logged. Tenant ids are Financial. Names
  are Personal.
- **HTTP resilience.** `Cotejo.ServiceDefaults` adds `AddStandardResilienceHandler()` to **every**
  `HttpClient` (`ConfigureHttpClientDefaults`). Its retry also re-sends POST, which is not safe for
  "create client" or "regenerate secret".
- **No unit of work yet.** Verified in `src/`: no unit-of-work port and no transaction/Outbox pipeline behaviour
  exist yet.

## Decision

### 1. New infrastructure project `Cotejo.Identity`

- `src/Cotejo.Identity` is a .NET library in the `Infrastructure/` solution folder. It owns all calls to the
  identity provider's admin API.
- It may reference `Cotejo.Application` (and `Domain` through it). It never references `Api`,
  `ServiceDefaults`, `AppHost`, `Data`, `Cache` or `Transport`.
- `Cotejo.Api` references it and calls `AddIdentity()` (an `IHostApplicationBuilder` extension, ADR-0004
  rule 4).
- Module slice: `Cotejo.Identity.Tenancy`, following the same rule ADR-0006 section 1 gives `Cache` and
  `Transport`.
- **This changes the configured layout and dependency rule.** `.devflow/config.md` must add `Identity` to the
  `Infrastructure/` list and to the projects `Api` depends on. ADR-0004 gets an amendment row equal to the
  infrastructure row. The architecture tests add `Cotejo.Identity`:
  - to `LayerGraph` and the infrastructure set;
  - to the module namespace rules.
- **Rejected placements:**
  - `Cotejo.Transport`: it is the message broker adapter, and mixing an HTTP admin client into it blurs the
    layer's responsibility.
  - `Cotejo.Api`: infrastructure adapters do not belong at the edge.
  - `Cotejo.Data`: unrelated to the database.

### 2. Port in Application

The port lives in `Cotejo.Application.Tenancy` (credentials belong to the Tenancy module). The indicative name
is `ITenantClientManager`. All members return `Result`/`Result<T>`, and no Keycloak type crosses the port.

| Operation | Returns | Failure kinds |
|---|---|---|
| `CreateAsync(tenantId, clientId, label, ct)` | `Result<IssuedCredential>` (client id, secret, created at) | `Unavailable`, `Unexpected` |
| `ListAsync(tenantId, ct)` | `Result<IReadOnlyList<CredentialSummary>>` (client id, label, created at); never a secret | `Unavailable`, `Unexpected` |
| `RotateSecretAsync(tenantId, clientId, ct)` | `Result<IssuedCredential>` | `NotFound`, `Unavailable`, `Unexpected` |
| `RevokeAsync(tenantId, clientId, ct)` | `Result` | `NotFound`, `Unavailable`, `Unexpected` |

- The secret is wrapped in a small type whose `ToString()` returns a fixed mask. It never goes into an
  `Error.Code` or `Error.Message`.
- The credential id exposed by the Api is the client id (`cotejo-int-...`). The machine needs it to request
  tokens, and Cotejo stores no mapping table.

### 3. New `ErrorKind.Unavailable` (amends ADR-0002)

- `Unavailable` maps to **503** ProblemDetails, with `code` = `identity.unavailable` and a `Retry-After` header.
- It is used for:
  - timeouts;
  - connection failures;
  - Keycloak 5xx;
  - a create whose outcome stays unknown (section 4).
- A Keycloak 4xx that Cotejo did not expect (bad request, 403 from missing provisioner rights) is a Cotejo
  bug or a misconfiguration. It is `Unexpected` (500).
- There is no 502 response.
- Keycloak response bodies never reach the client, and are logged only as status code plus a Cotejo error code.

### 4. Admin API adapter

- **Typed `HttpClient`, no Keycloak client library.** The surface is five endpoints, so Cotejo writes its own
  DTOs. A library would be a new dependency, and it would leak Keycloak types.
- **Provisioner token.** A `DelegatingHandler` obtains the provisioner token by client credentials and caches
  it until shortly before `exp`. The token and the secret are never logged.
- **Create** is one `POST /admin/realms/cotejo/clients` with the full representation:
  - client: confidential; service account on; standard flow, implicit and direct grants off;
  - attributes: `cotejo.managed = true` and access-token lifespan 300;
  - name: the label;
  - mappers: the ADR-0011 mappers (hardcoded `tenant_id`, `principal_type`, audience, hardcoded role `integration`).

  The client secret is then read with `GET .../client-secret`.
- **Resilience.**
  - Retries are **disabled for unsafe methods** (POST, PUT, DELETE) on this client. The standard handler's
    retry stays for GET only (`DisableForUnsafeHttpMethods`; the exact hook for the client configured by
    `ConfigureHttpClientDefaults` is **to verify**).
  - Attempt timeout 10 s, total timeout 30 s.
  - **No blind retry of create.** When the outcome of a create is unknown (timeout, connection reset), the
    adapter looks the pre-generated client id up once. If the client exists, it continues as a success.
    Otherwise it returns `Unavailable`. The caller may retry with a new request, which gets a new client id.
- **Listing** reads clients by the `cotejo-int-` prefix (paged), then keeps only clients that pass the
  ownership rule of ADR-0011 A7. This is acceptable for few tenants and is revisited when the counts grow.
- **Ownership** is checked in Cotejo code before every rotate or revoke (ADR-0011 A7). A client outside the
  rule is `NotFound`.
- **Logging.** Only `[LoggerMessage]` calls with event ids in a new range, 6000-6999 for `Cotejo.Identity`.
  - Never logged: secrets, tokens, request or response bodies.
  - The label is logged only with `[Personal]`; the tenant id only with `[Financial]`.
  - No `AddExtendedHttpClientLogging` with body or header capture.
  - The default `System.Net.Http.HttpClient.*` logs carry URLs with Keycloak client UUIDs, not secrets. These
    categories are set to Warning for this client outside Development.

### 5. Per-tenant limit

- At most **10** credentials per tenant. The setting `ApiCredentials:MaxPerTenant` defaults to 10 and is
  validated in the range 1-100.
- Create checks the count from `ListAsync` first. When the tenant is at the limit, it returns `Conflict` 409
  with `code` = `api_credentials.limit_reached`.
- The limit is soft under concurrency: two creates at the same moment may exceed it by one. This is accepted,
  because the limit is an abuse guard, not a financial invariant.

### 6. Label

- Required. After trimming, 1-64 characters from letters, digits, space, `.`, `_` and `-`. Otherwise
  `Validation` 400.
- Stored only as the Keycloak client's `name`. Never part of the client id.
- **Classified Personal**, because tenants may type a person's name. Never in logs (unless with `[Personal]`),
  span or metric tags, ProblemDetails or audit events. It is returned only by the list endpoint, to the owning
  tenant.

### 7. Audit: intent and outcome as Tenancy integration events

Every create, rotate and revoke writes two integration events from `Cotejo.Application.Tenancy.IntegrationEvents`
through the outbox (ADR-0008):

- `tenancy.api-credential-operation-requested.v1`
- `tenancy.api-credential-operation-completed.v1`

Fields:

- `OperationId` (UUID v7, links the two events);
- `Action` (`create`, `rotate`, `revoke`);
- `ClientId`;
- `ActorSubject` (Personal);
- `ActorPrincipalType`;
- `Outcome` (`succeeded` or `failed`), on the completed event only;
- `ErrorCode`, on a failed completion only;
- `OccurredAt` in UTC;
- `TenantId`, through `IIntegrationEvent`.

The trace id is not an event field: it is the outbox row's `traceparent`, and the Audit consumer reads it from
the envelope. Events never carry the secret, any token or the label.

The `Audit` module consumes them into `AuditEntry` (ADR-0006 matrix: Audit may handle Tenancy). Its consumer
and table are a separate task. Until then the outbox rows are the durable record.

**Order and failure behaviour.** No database transaction is open while Keycloak is called.

1. Transaction 1 commits the `requested` event. If this fails, the request fails with 500 and Keycloak is
   never called. No action is ever unaudited.
2. Cotejo calls Keycloak.
3. Transaction 2 commits the `completed` event, with outcome `succeeded` or `failed`.
   - **If Keycloak succeeded but transaction 2 fails**, the operation is not undone. Undoing is impossible for
     rotate and revoke, and undoing a create would hide what happened. The adapter logs one Error with the
     operation id, action and client id, and nothing else. The response still succeeds, and the secret is
     returned once. The audit trail shows a `requested` event with no `completed` event, which Audit reports
     as **outcome unknown**. Keycloak admin events (ADR-0011 section 5) let an operator confirm it.
   - Both paths are tested.

There is no unit-of-work port or transaction behaviour yet, so the task that implements this adds the minimal
unit-of-work port of ADR-0006 section 6 (Application port, Data implementation on the scoped `CotejoDbContext`
inside `CreateExecutionStrategy()`). It is used twice per operation. A future transaction/Outbox pipeline
behaviour must not wrap these commands in a single transaction spanning the Keycloak call: they opt out, or
the orchestration runs outside it.

### 8. Endpoints (summary for the tasks)

| Endpoint | Response |
|---|---|
| `POST /api/v1/api-credentials` | 201 with `clientId` and `clientSecret` once, plus `Cache-Control: no-store` and `Pragma: no-cache` |
| `GET /api/v1/api-credentials` | 200, no secrets |
| `POST /api/v1/api-credentials/{clientId}/rotate` | 200 with the new secret once, `no-store` |
| `DELETE /api/v1/api-credentials/{clientId}` | 204; 404 when it does not exist, belongs to another tenant, or was already revoked |

- All four require `principal_type = user` and `tenant-admin` (ADR-0011 A6).
- The tenant comes only from `ITenantContext` (ADR-0012).
- A `tenantId` field in the body or query is rejected with 400 (the request contract has no such member and
  unknown members fail validation). Headers are ignored.
- Revoke is idempotent in effect (the client stays deleted). The status of a repeated revoke is 404.

## Alternatives considered

- **Adapter inside `Cotejo.Api`**: no new project, but puts infrastructure in the edge, against the
  configured layering. Rejected.
- **Adapter inside `Cotejo.Transport`**: no layout change, but wrong responsibility. Rejected.
- **A Keycloak admin client library** (e.g. community `Keycloak.*` packages): less code, but a new dependency
  with uneven maintenance, and its types tend to leak. Rejected for five endpoints.
- **Cotejo stores credentials in its own table** (tenant to client id mapping): fast listing and a hard limit
  with a lock, but a second source of truth next to Keycloak (ADR-0011 section 7). Rejected for v1.
- **Audit by log only**: cheap, but logs are not a durable, queryable trail and ADR-0010 bars tenant ids from
  logs. Rejected.
- **Tenancy writes directly to an audit table**: crosses module schemas (ADR-0006 section 5). Rejected.
- **Single outcome event after Keycloak**: loses the record when the write after the Keycloak call fails.
  Rejected in favour of intent plus outcome.
- **Compensating a create when the audit write fails** (delete the new client): hides a real action and can fail
  too. Rejected.
- **Overlapping old and new secrets on rotation**: Keycloak's secret-rotation policy supports it, but it adds
  configuration and was not required (ADR-0011 A5). Rejected for v1.
- **A 502 for Keycloak errors**: callers cannot act on it differently from a 503, and it implies the client
  can see an upstream. Rejected; the split is 503 or 500.

## Consequences

- The human changes `.devflow/config.md` (layout and dependency rule). ADR-0004 gets an amendment for
  `Cotejo.Identity`. Architecture tests cover the new project. A new log event-id range 6000-6999 is added to
  ADR-0010 section 3.
- ADR-0002 gains `ErrorKind.Unavailable` mapped to 503, and the `Result` to ProblemDetails mapping in
  `Cotejo.Api` extends accordingly.
- The Tenancy module gets its first integration events. The Audit consumer and `AuditEntry` are a follow-up.
- Each credential operation uses two short transactions and one or two Keycloak calls. Listing cost grows
  with the total number of managed clients in the realm.
- Integration tests for the adapter run Keycloak through `Testcontainers.Keycloak` with the Development realm
  file.

## Resolved questions (answered by the human on 2026-12-07)

- The layout change is approved: `Cotejo.Identity` lives in `Infrastructure/`, and `Api` depends on it (`.devflow/config.md` updated).
- The default limit of 10 credentials per tenant is confirmed.
- Live tokens may stay valid up to about 5 minutes after a revocation or rotation (ADR-0011 A5).
- Audit entries for credential operations are retained for **at least one year**. Tenants have **no access** to their credential audit trail: no tenant-facing audit endpoint exists. Only Cotejo operators read it.
- Tenant onboarding (creating a tenant and its first `tenant-admin`) must be automatic, through an endpoint. That is a separate decision outside this ADR; see the tenant provisioning tasks.
