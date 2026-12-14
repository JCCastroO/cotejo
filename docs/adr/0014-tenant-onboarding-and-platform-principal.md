# 0014. Tenant onboarding and the platform principal

- Status: Accepted
- Date: 2026-12-07
- Deciders: João Carlos de Castro Oliveira
- Accepted on: 2026-12-07 by João Carlos de Castro Oliveira (issue #138)
- Amends: ADR-0011 sections 2 and 4 (token contract, roles), only through this ADR. ADR-0011 and ADR-0013 are
  not edited.
- Depends on: ADR-0012 (tenant context and EF Core isolation guard, issue #117). Section 3 lists what ADR-0012
  must provide.

## Context

The human decided that onboarding is automatic. One endpoint creates the tenant and its first `tenant-admin`
user. Only back-office systems call it, with a platform-level credential that is not tied to any tenant. There
is no public signup.

What is already decided:

- **ADR-0011:**
  - one realm, `cotejo`;
  - a `tenant_id` claim holding one GUID string, and a `principal_type` claim (`user` or `service`);
  - roles `viewer`, `analyst`, `tenant-admin` and `integration`;
  - requests fail closed when the tenant is missing, malformed or inconsistent;
  - Keycloak is the source of truth for tenant ids;
  - one login belongs to one tenant;
  - the provisioner `cotejo-provisioner` has only `view-clients` and `manage-clients`.
- **ADR-0011 §7 and §8:** a later check that a token's tenant is an active `Tenant` (issue #136).
- **ADR-0013:** `Cotejo.Identity` (accepted, and in `.devflow/config.md`) owns all Admin API calls, behind
  Application ports. It also fixes these rules:
  - `ErrorKind.Unavailable` maps to 503;
  - unsafe HTTP calls are never retried;
  - no database transaction is open during a Keycloak call;
  - audit is recorded as intent plus outcome through Tenancy integration events. Audit (#134) consumes them,
    keeps them at least 1 year, and tenants cannot see them.
- **ADR-0006:** the Tenancy module owns `Tenant`, in the `tenancy` schema.
- **ADR-0008:**
  - the outbox is written in the business transaction;
  - a unique violation (`23505`) aborts the PostgreSQL transaction;
  - Development seeders use fixed ids and `ON CONFLICT DO NOTHING`.
- **ADR-0010:**
  - tenant ids are Financial;
  - names, e-mails and CPF/CNPJ are Personal.

## Decision

### 1. Platform principal

- **Token.** A third `principal_type` value, **`platform`**, and a new `cotejo-api` client role,
  **`platform-admin`**. A platform token carries **no `tenant_id`**.
- **Who calls in v1.** Only **back-office systems**. Each has its own confidential client, named
  `cotejo-backoffice-<system>` (e.g. `cotejo-backoffice-ops`):
  - client credentials only;
  - hardcoded `principal_type = platform`;
  - Hardcoded Role `cotejo-api.platform-admin`;
  - audience `cotejo-api`;
  - no `tenant_id` mapper and no `cotejo-user` scope;
  - access-token lifespan 300 s.

  Realm admins create these clients by hand. The Development realm file includes `cotejo-backoffice-dev`.
  The provisioner never creates or touches them: the ADR-0011 A7 ownership rule excludes them, and a test
  asserts it. Because each system has its own client, the audit actor tells systems apart.
- **No staff logins in v1.** Personal staff logins (human platform users with MFA, identified by person in the
  audit) are a **follow-up**. They need their own design: a separate client and scope, MFA enforcement, and
  their effect on the audit actor. They do not reuse the tenant user scope.
- **Check order.** This replaces the order in ADR-0011 §2. `principal_type` is checked first, then the claims
  that type requires:

  | Principal | Must have | Must not have | Otherwise |
  |---|---|---|---|
  | `user` | exactly one valid `tenant_id`; no `integration` or `platform-admin` role | — | 403 `auth.tenant_missing`, `auth.tenant_invalid` or `auth.principal_invalid` (as ADR-0011) |
  | `service` | exactly one valid `tenant_id`; role `integration` and no other `cotejo-api` role | — | same |
  | `platform` | role `platform-admin` and no other `cotejo-api` role | any `tenant_id` claim (even empty) | 403 `auth.principal_invalid` |
  | missing or other value | — | — | 403 `auth.principal_invalid` |

- **Keeping platform and tenant tokens apart:**
  - The fallback authorization policy becomes **`TenantPrincipal`**: authenticated, `user` or `service`,
    with a resolved tenant. Every tenant endpoint's role policy includes it.
  - Platform endpoints live only under **`/api/v1/platform/`**, in one route group with the **`PlatformAdmin`**
    policy (`principal_type = platform` and role `platform-admin`).
  - A platform token on a tenant endpoint, or a tenant token on a platform endpoint, gets 403
    `auth.forbidden`.
  - An integration test enumerates every endpoint in the `EndpointDataSource`. Each must have exactly one
    of: `TenantPrincipal` (directly or through its role policy), `PlatformAdmin`, or a place on the anonymous
    allow-list. No endpoint accepts both kinds of principal.

### 2. "No tenant" without a fake tenant context

- `ITenantContext` (ADR-0012) is **never resolved** for a platform request. Reading it throws, as it does for
  any unresolved request (fail closed). A platform handler therefore cannot use tenant-scoped code by
  accident.
- A separate read-only accessor in `Cotejo.Application.Abstractions` exposes who is acting. The indicative
  name is `ICurrentActor`; ADR-0012 may merge it with its actor seam. It returns:
  - kind: `User`, `Service` or `Platform`;
  - subject (`sub`, Personal);
  - client id (`azp`).

  Platform handlers depend on it, never on `ITenantContext`.
- Platform handlers live in `Cotejo.Application.Tenancy` (sub-namespace `Platform`). If a platform command
  must write tenant-owned data, it opens the ADR-0012 **explicit, audited system scope** for one named tenant.
  Onboarding needs no such scope (§3).

### 3. Requirements on ADR-0012 (EF guard and outbox)

- `Tenant` and the onboarding request (§5) are **not** `ITenantOwned`. They are the registry of tenants, so the
  tenant query filter never applies to them. An architecture test asserts that `Tenant` does not implement
  `ITenantOwned`.
- Tenant principals read only their own `Tenant`, by the id from `ITenantContext`. Methods that list or search
  `Tenant`s are called only from `...Tenancy.Platform` handlers. An ArchUnitNET rule enforces this.
- With no tenant context and no system scope open, any query on `ITenantOwned` throws. This is how the guard
  treats platform calls.
- **Outbox writer rule.** This extends the check in ADR-0012:
  - If a tenant context is resolved, `evt.TenantId` must equal it.
  - If no tenant context is resolved, enqueueing is allowed only when the current actor is `Platform`, or the
    ADR-0012 system scope is open.
  - Otherwise the writer throws.

  Onboarding events carry the new tenant's id as `TenantId`.

### 4. Tenant ids, onboarding fields and the `Tenant` aggregate

- **Cotejo generates the tenant id** (UUID v7) inside the onboarding command; callers never supply it.
  - The id is first written as the pending `Tenant` row.
  - Keycloak receives it on the admin user's `tenant_id` attribute.
  - From then on Keycloak is the source of truth for tokens (ADR-0011 §7). `Tenant` is Cotejo's mirror and
    registry.
- **Request fields.** All are required. There is no plan or subscription in v1.

  | Field | Rule | Stored in Cotejo | Classification |
  |---|---|---|---|
  | `legalName` | Trimmed, 1-200 characters; **not unique** | `tenancy.tenants.legal_name` | Business data. Logged only with `[Personal]`, never in events, tags or ProblemDetails, because an individual microentrepreneur's (MEI) legal name contains a person's name |
  | `cnpj` | See below; **unique across tenants** | `tenancy.tenants.cnpj`, normalized | **Personal** (ADR-0010 lists CPF/CNPJ). Never in logs, events, tags or ProblemDetails |
  | `adminEmail` | Valid e-mail, at most 254 characters, compared lower-case | **No**; sent to Keycloak only | Personal |
  | `adminFirstName`, `adminLastName` | Trimmed, 1-100 characters each | **No**; sent to Keycloak only | Personal |

- **CNPJ value object** (`Cotejo.Domain.Tenancy`, no packages):
  - Input may include the usual mask (`.`, `/`, `-`). It is normalized to 14 upper-case characters before
    validation and storage.
  - **The first 12 characters may be digits or letters `A-Z`.** Brazil has issued alphanumeric CNPJs since
    July 2026 (Receita Federal IN 2.229/2024). The last 2 characters are numeric check digits.
  - The check digits are computed with the official modulo-11 weights. A character's value is its ASCII code
    minus 48, so digits keep their usual value; the algorithm is **to verify** against the Receita
    specification and its published examples.
  - A sequence made of one repeated character (e.g. `00000000000000`) is rejected.
  - Numeric-only CNPJs, the only kind the human mentioned, are the special case where all 12 characters are
    digits.
  - An invalid value is a `Validation` error (400).
- **`Tenant`** (`Cotejo.Domain.Tenancy`):
  - fields: id (supplied to the constructor), `LegalName`, `Cnpj`, status (`Pending`, `Active` or
    `Suspended`), `CreatedAt`, `ActivatedAt`;
  - transitions: `Pending` to `Active`, and `Active` to `Suspended` and back. Any other transition is a
    `Conflict` error;
  - `Pending` is never shown to tenants.
- **Table** `tenancy.tenants`:
  - primary key `id`;
  - **unique index `ux_tenants_cnpj` on `cnpj`**, covering every status. A pending or suspended tenant
    keeps its CNPJ; freeing it is part of the "abandon onboarding" follow-up;
  - no unique index on `legal_name`.

### 5. Onboarding consistency and idempotency

- **Store.** Idempotency keys are stored in **`tenancy.onboarding_requests`**, owned by Tenancy:
  - columns:
    - `id`;
    - `caller_client_id`;
    - `idempotency_key` (1-64 printable ASCII characters);
    - `request_hash` (SHA-256 of the canonical request: all five fields trimmed, CNPJ normalized, e-mail
      lower-cased);
    - `tenant_id`;
    - `status` (`Pending`, `Completed` or `Rejected`);
    - `keycloak_user_id`;
    - `invite_sent_at`;
    - `lease_until`;
    - `created_at`;
    - `completed_at`;
    - `last_error_code`;
  - a unique index on `(caller_client_id, idempotency_key)`;
  - no raw Personal data; only the hash;
  - rows are kept at least as long as the audit (1 year); purging them is a follow-up.
- **Order of steps.** A resumable state machine. No database transaction is open during Keycloak calls.
  1. **Transaction 1.**
     - **CNPJ check first, before any Keycloak call.**
       - Look the normalized CNPJ up in `tenancy.tenants`.
       - If a tenant already holds it, the request is **rejected** with `onboarding.cnpj_taken` (409).
         Keycloak is never called. The response never says which tenant holds it.
     - Otherwise insert, in one transaction:
       - the onboarding request (`Pending`, lease 60 s);
       - the `Tenant` (`Pending`, with the CNPJ);
       - the outbox event `tenancy.tenant-onboarding-requested.v1`.
     - Two concurrent requests can pass the check together. **The unique index `ux_tenants_cnpj` is the
       backstop:**
       - On `23505` for that index, the transaction is rolled back, since the violation aborts it.
       - The command then records the rejection as in the pre-check path, in a new transaction.
       - Any other `23505` is `Unexpected`.
     - **A rejection** writes the onboarding request as `Rejected` with `onboarding.cnpj_taken`, plus the
       requested and completed audit events (outcome `rejected`). Their `TenantId` is the generated id, which
       never becomes a `Tenant`; Audit stores it as is. A retry with the same key replays the 409.
  2. **Create the Keycloak user.**
     - Username = e-mail; first and last name from the request.
     - Attributes `tenant_id` and `cotejo.onboarding_id`, and the required actions of §7.
     - On 409, look the user up.
       - If its `cotejo.onboarding_id` matches this request, an earlier attempt created it: continue.
       - Otherwise the request becomes `Rejected` with `onboarding.admin_email_taken` (409). Duplicate e-mails
         are disabled in the realm. The pending `Tenant` stays `Pending` and holds its CNPJ until the abandon
         follow-up.
     - Store `keycloak_user_id`.
  3. **Assign client role `cotejo-api.tenant-admin`.** Assigning it again has no further effect.
  4. **Send the invite** (§7), unless `invite_sent_at` is already set. Then set `invite_sent_at`.
  5. **Transaction 2.**
     - `Tenant` becomes `Active`; the request becomes `Completed`.
     - Outbox events `tenancy.tenant-onboarded.v1` and the completed audit event.
- **Retries with the same key, from the same caller:**

  | Stored state | Same hash | Different hash |
  |---|---|---|
  | `Completed` | Replay the original result (201, same body, header `Idempotent-Replayed: true`) | 409 `onboarding.idempotency_key_reused` |
  | `Rejected` | Replay the original error (e.g. 409 `onboarding.cnpj_taken`) | 409 `onboarding.idempotency_key_reused` |
  | `Pending`, lease not expired | 409 `onboarding.in_progress` with `Retry-After` | 409 `onboarding.idempotency_key_reused` |
  | `Pending`, lease expired | Take the lease (conditional `UPDATE`) and **resume** from the first unfinished step | 409 `onboarding.idempotency_key_reused` |

  The idempotency check runs **before** the CNPJ check. A replayed, completed request therefore returns 201;
  it does not get 409 `cnpj_taken` for its own tenant.
- **No automatic compensation.**
  - A failure in steps 2 to 5 leaves the request `Pending` and resumable. The caller sees 503
    `identity.unavailable` or 500, and retries with the same key.
  - Nothing is deleted. Deleting could race a resumed attempt and would hide the audit trail.
  - A pending tenant is harmless:
    - it is not `Active`;
    - its admin has no password until the invite is used;
    - the active-tenant check (#136, required before go-live) rejects its tokens.
  - An explicit "abandon onboarding" operation is a follow-up: it deletes the Keycloak user, marks the
    request `Rejected`, and frees the CNPJ, for example by deleting the pending `Tenant`.
- **Fault-injection tests.** For a failure at each step from 1 to 5, followed by a retry with the same key, the
  result is exactly one `Tenant`, one Keycloak user, one invite and one completed event.

### 6. Privilege model: a separate `cotejo-onboarding` client

- A new confidential client, **`cotejo-onboarding`**, uses client credentials only. Its service account holds
  only these `realm-management` roles:
  - **`manage-users`**;
  - **`view-users`**;
  - **`query-clients`**, only if it is needed to look up the `cotejo-api` role.

  **Tests verify the minimum set.** Each of the following must get 403:
  - `GET /clients/{id}/client-secret`;
  - creating a client;
  - updating the realm;
  - assigning a `realm-management` role.

  **Amendment (task #142): how the adapter resolves the `tenant-admin` role.** Assigning a client role needs the
  role id and the `cotejo-api` client's internal id. Against the pinned Keycloak 26.8, `manage-users` and
  `view-users` get 403 on `GET clients` and on `GET clients/{id}/roles/{name}`, and adding `query-clients` alone
  does not help (the client list comes back empty). The adapter therefore reads the admin console's endpoint
  `GET admin/realms/{realm}/ui-ext/available-roles/users/{id}?search=tenant-admin`, which needs user-management
  rights only. **This endpoint is undocumented and is not a stable contract.** The Keycloak and Mailpit
  integration tests against the pinned Keycloak 26.8 are the upgrade guard: a Keycloak bump must keep them green.
  If the endpoint changes, the fallback is to grant `query-clients` and `view-clients` (note that `view-clients`
  can read client secrets, which breaks the minimum-set tests above), or to put fixed role and client UUIDs in the
  realm file and in configuration, and use only documented endpoints.
- **Why a separate client:**
  - tenant credential self-service is triggered by tenants and runs often; it never holds `manage-users`;
  - onboarding is platform-only and rare; it never holds `manage-clients`;
  - Keycloak admin events show which path acted;
  - the two secrets can be rotated independently.

  Both secrets live in the same Api process, so the separation limits blast radius per code path, not per
  process.
- **Limits on realm-wide `manage-users`.** The adapter:
  - only updates or deletes users that carry its own `cotejo.onboarding_id` attribute;
  - never changes an existing user's `tenant_id`;
  - assigns no role other than `tenant-admin`.

  Keycloak admin events are on. Keycloak fine-grained admin permissions, which can limit user management to a
  group, are a later hardening step, **to verify** on the pinned version.
- **Port and adapter.**
  - The port lives in `Cotejo.Application.Tenancy` (indicative name `ITenantAdminProvisioner`). Operations:
    - create or find the user;
    - assign `tenant-admin`;
    - send the invite;
    - get and delete, used by the abandon follow-up.
  - The adapter lives in `Cotejo.Identity.Tenancy` and follows ADR-0013 §4:
    - typed client;
    - no unsafe retries;
    - timeouts;
    - no bodies, e-mails, names or passwords logged;
    - no Keycloak types across the port.

### 7. First-user credential flow: invite e-mail

- The admin user is created with required actions **`UPDATE_PASSWORD`** and **`VERIFY_EMAIL`**. Keycloak then
  sends `execute-actions-email` with a **72 h** link lifetime:
  - the lifetime is set by `Onboarding:InviteLinkLifetime`, default 72 hours. Configure it as `3.00:00:00`:
    .NET parses `72:00:00` as 72 days, and the adapter rejects values above 30 days;
  - it is passed as the `lifespan` parameter of each call.
- No password ever passes through Cotejo, and the endpoint never returns a secret. A repeated call therefore
  cannot leak one.
- **Sender address.** Keycloak sends the e-mail, so the sender is the realm's SMTP **`from`** address. It is
  environment configuration of the realm, not of Cotejo:
  - The Development realm file sets a fixed dev address and points SMTP at Mailpit.
  - Other environments set `from`, host and credentials when the realm is deployed. Use import-file
    placeholders if the pinned Keycloak supports them (**to verify**, as in ADR-0011 §6).
  - A Cotejo setting such as `Onboarding:InviteFromAddress` is **not** used. Cotejo would have to write
    realm settings, which needs `manage-realm`, and the onboarding client must not hold it (§6).
- **Development e-mail.** A Mailpit container in the AppHost:
  - added with `AddContainer` and a pinned image tag (MIT; no new NuGet package; recorded in an ADR-0005
    note);
  - tests use the same image through the generic Testcontainers API.
- **Response.**
  - The 201 body carries `tenantId`, `status` (`active`) and `adminInvitation` (`sent`).
  - `Location` points to `/api/v1/platform/tenants/{id}` once the GET endpoint (#146) exists.
- **Expired invites.** Resending an invite is a platform operation that belongs with #146.
- **Rejected alternative: a temporary password returned once** (see Alternatives considered).

### 8. Audit of platform actions

- The same pattern as ADR-0013 §7:
  - `tenancy.tenant-onboarding-requested.v1` is written in transaction 1;
  - `tenancy.tenant-onboarding-completed.v1` is written when the request ends, with outcome `succeeded` or
    `rejected` and an error code.
- Fields:
  - `OperationId` (the onboarding request id);
  - `ActorPrincipalType = platform`;
  - `ActorSubject`;
  - `ActorClientId`;
  - `Outcome`;
  - `ErrorCode`;
  - `OccurredAt`;
  - `TenantId` (the new tenant, or the unused generated id for a rejection in step 1).
- **Never carried:** the CNPJ, the legal name, the admin e-mail or names, the idempotency key, or any secret.
  The same applies to logs, span tags and ProblemDetails, so a `cnpj_taken` response does not echo the CNPJ.
- Audit (#134) stores these events with the same 1-year minimum retention, and tenants have no access.
  `tenancy.tenant-onboarded.v1` is the business event that other modules may consume. It carries the tenant id
  and status only.

### 9. Development seed backfill

- A Development seeder in `Cotejo.Data.Tenancy` (ADR-0008 seed amendment) inserts tenants A
  (`00000000-5eed-0000-0000-000000000001`) and B as `Active`, with `ON CONFLICT DO NOTHING`.
- Their legal names are fixed, and their CNPJs are fixed and valid. Use test CNPJs that pass the check digits
  and are clearly fake.
- It runs only in Development. The ids are shared with the realm file and `MessagingDevelopmentSeeder`.
- It must land before #136, so the seeded users and clients keep working.
- There is no backfill outside Development, because no real tenants exist yet.

### 10. Go-live requirements

These are needed **before the first customer goes live**. They are part of the plan, not optional follow-ups:

- **#146**: list, suspend and reactivate tenants (platform), plus resending an invite.
- **#136**: the active-tenant check. Tokens of `Pending`, `Suspended` or unknown tenants are rejected.

Without #136, suspending a tenant has no effect and a pending tenant's admin could act after completing the
invite. Without #146, there is no way to stop a tenant.

Personal staff logins with MFA (§1) and "abandon onboarding" (§5) are follow-ups and do not block go-live.

### 11. The active-tenant check and its cache (issue #136)

Implemented as the `ITenantResolver` of ADR-0012 (`ActiveTenantResolver`, `Cotejo.Application.Tenancy.Resolution`),
called once per request by the Api edge step, so handlers, repositories and the EF guard did not change.

- **Rule.** A `user` or `service` token's `tenant_id` must belong to an `Active` `Tenant`. `Pending`, `Suspended` and
  unknown tenants get 403 `auth.tenant_inactive`, for both principal kinds; the body never carries the tenant id.
  `platform` tokens skip the check and never read the registry. A `Pending` tenant's admin who completed the invite is
  therefore rejected until the tenant is activated.
- **Cache.** Per instance, in memory (no Redis, no new package):
  - **positive TTL 30 s** for an `Active` answer;
  - **negative TTL 5 s** for an unknown, `Pending` or `Suspended` answer, so a flood of random ids does not turn into
    one query each, and an activation is noticed within seconds;
  - **invalidation is time-based only, per instance.** There is no cross-instance signal: a suspension takes effect
    on every instance within the positive TTL (at most 30 s after the status change). Platform suspend and reactivate
    (#146) need no cache call. Moving to event-based invalidation is a later option if 30 s proves too long.
  - the key is the tenant id; it is never logged, tagged or written in a cache-key log. Expired entries are swept when
    the cache holds 1024 entries or more.
- **Registry unavailable.** If the lookup throws (database down, timeout), the request fails closed with 503
  `auth.tenant_registry_unavailable` (`ErrorKind.Unavailable`); the failure is not cached and is logged without the
  id and without the exception message. A tenant already in the positive cache keeps working until its TTL ends.
- **Dev seed.** The #139 Development seeder inserts tenants A and B as `Active` (§9), so the seeded realm users and
  clients keep working; `DevelopmentSeedingTests` verifies it.
- **Not covered.** The integration-event dispatcher does not call the resolver (ADR-0012): committed events are
  still processed for a suspended tenant.

## Alternatives considered

- **Platform tokens with a fake or "system" `tenant_id`.** One claim shape for everything, but every check
  would have to special-case a magic id, and a leaked platform token could reach tenant data under it.
  Rejected.
- **Staff as users with a `platform-admin` role in the tenant clients' scope.** This mixes two populations in
  one scope, and a wrong mapping could give a tenant user platform rights. Rejected; personal staff logins are
  a separate follow-up.
- **Extend `cotejo-provisioner` with `manage-users`.** One secret fewer, but every tenant self-service call
  would run with user-management power. Rejected.
- **Caller-supplied tenant id.** It makes idempotency trivial, but callers would choose security-relevant
  identifiers and could collide. Rejected; idempotency comes from the key.
- **Unique CNPJ enforced only by a pre-check.** Two concurrent onboardings can both pass it. Rejected. The
  unique index is the guarantee and the pre-check is the fast path.
- **Unique index on CNPJ only for `Active` tenants (partial index).** It would let a second onboarding take a
  CNPJ that a pending onboarding still holds. Rejected; abandoning an onboarding frees the CNPJ explicitly.
- **Numeric-only CNPJ validation.** Simpler, but it rejects valid alphanumeric CNPJs issued since July 2026.
  Rejected.
- **Compensate by deleting the Keycloak user on failure.** No pending state remains, but it races resumed
  attempts and erases evidence. Rejected in favour of a resumable pending state.
- **Generic idempotency middleware with stored responses.** Reusable, but it stores response bodies, which
  contain Personal data, and adds a cross-cutting component for one endpoint. Rejected for now. Revisit when a
  second idempotent endpoint appears.
- **Temporary password returned once.** No SMTP needed, but Cotejo would handle a human password, return it
  once with `no-store` and keep it out of every log, and the first login would not prove the e-mail address.
  Rejected; the human chose the invite e-mail.
- **A Cotejo setting for the invite sender address.** Cotejo would need realm-write rights (`manage-realm`) to
  apply it. Rejected; the sender is realm SMTP configuration.

## Consequences

- The ADR-0011 token contract gains `principal_type = platform` and the role `platform-admin`. Claim
  evaluation now starts with `principal_type` (#123, and O3).
- The realm gets (#120, and O3/O4):
  - `cotejo-backoffice-dev`;
  - `cotejo-onboarding`;
  - the `platform-admin` role;
  - SMTP settings for Mailpit, including the dev `from` address;
  - duplicate e-mails turned off.
- New tables, in the first Tenancy migration:
  - `tenancy.tenants`, with the unique index `ux_tenants_cnpj`;
  - `tenancy.onboarding_requests`.
- The first Tenancy integration events beyond ADR-0013's.
- The CNPJ check-digit algorithm, including alphanumeric CNPJs, is pure Domain code with unit tests built from
  Receita examples.
- ADR-0012 (Accepted 2026-12-07) implements §3: `ITenantContext`, `ICurrentActor`, the EF guard and the
  outbox writer rule.
- #146 and #136 are go-live blockers (§10). #136 skips platform tokens and treats `Pending` and `Suspended`
  tenants as inactive.
- Two Admin-API secrets (`cotejo-provisioner`, `cotejo-onboarding`) are AppHost secret parameters.
- E-mail delivery becomes a dependency of onboarding. Production SMTP and the production `from` address are
  undecided, like production Keycloak.

## Resolved questions (answered 2026-12-07)

1. **First-user credential.** Invite e-mail (set password + verify e-mail), 72 hours link lifetime (configured as
   `3.00:00:00`, not `72:00:00`, which .NET reads as 72 days). The sender
   address is environment configuration (realm SMTP `from`); Development uses Mailpit. The temporary password
   is rejected (§7).
2. **Onboarding fields and uniqueness.** Left to the team, and recorded in §4:
   - required `legalName` (not unique) and `cnpj` (unique; 409 `onboarding.cnpj_taken`);
   - required admin e-mail and first/last name, sent to Keycloak only;
   - no plan or subscription in v1.

   The architect extended the CNPJ rule to alphanumeric CNPJs and keeps CNPJ and legal name out of events and
   logs.
3. **Callers.** Back-office systems only in v1. Personal staff logins with MFA are a follow-up (§1).
4. **List, suspend and reactivate before go-live.** Yes. #146 and #136 are required before the first customer
   goes live (§10).
