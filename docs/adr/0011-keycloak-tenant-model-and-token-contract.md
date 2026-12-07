# 0011. Keycloak tenant model and access-token contract

- Status: Accepted (sections 1-11); **Amendment 1 Proposed** (pending human confirmation, see the end)
- Date: 2026-12-07
- Deciders: João Carlos de Castro Oliveira
- Accepted on: 2026-12-07 by João Carlos de Castro Oliveira (answers to the open questions of the Proposed
  draft, recorded in "Resolved questions")

## Context

The goal is to configure Keycloak so that Cotejo can serve several client companies (tenants). There is
no authentication code yet. What exists today (verified in `src/`):

- ADR-0006 names a `Tenancy` module ("Organization, mirrored Keycloak users, SaaS subscription"; aggregates
  `Tenant`, `TenantUser`), so Keycloak as the identity provider is implied by the spec, but Keycloak is not
  in the `## Stack` of `.devflow/config.md` and no ADR recorded it before this one.
- The tenant id exists only as `Guid TenantId` on `IIntegrationEvent`
  (`Cotejo.Application.Abstractions.Messaging`), the `tenant_id` column of `messaging.outbox_messages`
  (written by `OutboxWriter` from `evt.TenantId`), and the Development seed GUID
  `00000000-5eed-0000-0000-000000000001` (`MessagingDevelopmentSeeder.TenantId`).
- ADR-0010 section 10 (O6) classifies tenant ids as **Financial** (`CotejoDataTaxonomy.Financial`): never in
  logs, scopes, span tags, metric tags or ProblemDetails. Tokens, secrets and `Authorization` headers are
  never logged.
- ADR-0004 rule 3: Aspire client integrations live only in the infrastructure project that owns them.
  `LayerGraph.InfrastructurePackages` (architecture tests) bans `Aspire.*` from Domain and Application.
- ADR-0002 `ErrorKind` has no `Unauthorized`/`Forbidden` kind; ADR-0010 section 9 fixes ProblemDetails
  at the edge (`code` extension, no trace id).
- The AppHost (Aspire 17.0.1) orchestrates PostgreSQL, Redis and RabbitMQ; passwords are Aspire
  parameters in user-secrets.

Facts given by the human (see "Resolved questions"): tenants are customer companies; few tenants to start;
in v1 one login belongs to exactly one tenant; no per-tenant identity providers for now; tenants will create
their own API credentials (client-credentials grant) through Cotejo self-service endpoints, and
service-to-service clients are needed now; Keycloak is the source of truth for tenant ids.

## Criteria

| Option | Isolation | Scales to many tenants | User in several tenants | Per-tenant IdP (SSO) | Api validation cost | Ops / provisioning cost |
|---|---|---|---|---|---|---|
| **A. Realm per tenant** | Strongest: separate users, keys, sessions, settings | Poor: Keycloak startup, memory and admin UI degrade with hundreds of realms | Only as separate accounts, one per realm | Yes, per realm | High: one issuer and JWKS per tenant; the Api must resolve the issuer dynamically and keep a trusted-issuer list in sync | High: creating a tenant creates a realm (clients, mappers, roles, flows) |
| **B. Single realm, tenant as a user attribute mapped to a claim** | Logical: one realm, the tenant is data on the user | Good | Awkward: a multivalued attribute gives an array claim and no "active tenant" | Only realm-wide IdPs (no per-tenant routing) | Low: one issuer, one audience, one claim | Low: a tenant is a value |
| **C. Single realm + Keycloak Organizations** (GA since Keycloak 26) | Logical, with first-class membership | Good | Yes: a user can be a member of several organizations; a specific organization can be requested at login | Yes: IdPs can be linked to an organization (domain-based redirect) | Low-medium: one issuer; the organization claim's default shape is keyed by alias, so a mapper or attribute must expose the Cotejo tenant GUID (**to verify** on the pinned version) | Medium: organization APIs, membership management |

## Decision

**Single realm `cotejo`. The Api depends only on a Cotejo-owned token contract (section 2), not on how
Keycloak models tenants. In v1 one login belongs to exactly one tenant: for people the tenant is a
single-valued, admin-managed user attribute (option B); for machine clients it is a hardcoded claim on a
per-tenant confidential client (section 3). Keycloak Organizations (option C) is the documented migration
path (section 8) and keeps the same claim.** Realm per tenant (option A) is rejected.

### 1. Keycloak as a technology

- Keycloak is the identity provider (OpenID Connect) and the **source of truth for tenant ids** (section 7).
  This ADR records it as a new technology next to the configured stack. In v1 it runs only in local
  development and tests, through the AppHost and Testcontainers; production hosting of Keycloak (database,
  HA, hostname, TLS, backups) is out of scope and needs its own decision.
- Container image: pinned to the default tag of the `Aspire.Hosting.Keycloak` version used by the AppHost
  (read from the package, as ADR-0005 does for the other images); any Testcontainers Keycloak fixture uses
  the same tag. Bump both together. The exact tag is recorded by the task that adds the AppHost resource.
- Keycloak state is ephemeral in Development: no data volume. The realm file (section 6) is the source of
  truth and is re-imported on every start, so the running realm cannot drift from the file. Keys, sessions,
  tokens and tenant clients created through the self-service endpoints during a run are lost on restart.

### 2. Access-token contract (what the Api relies on)

| Item | Rule |
|---|---|
| Token | Keycloak access token, JWT, asymmetric signature (RS256 or the realm default asymmetric algorithm). ID and refresh tokens are never sent to the Api |
| Issuer (`iss`) | Exactly `{keycloak-base-url}/realms/cotejo`. One trusted issuer, from configuration |
| Audience (`aud`) | Must contain `cotejo-api` (Keycloak Audience mapper on every client that calls the Api). `azp` is not checked |
| Lifetime | `exp` and `nbf` validated; access-token lifespan 5 min (Keycloak default); Api clock skew 30 s (not the 5 min framework default) |
| `tenant_id` | JSON **string**, single value, canonical lower-case GUID in `D` format (36 chars, e.g. `00000000-5eed-0000-0000-000000000001`), the same value as `TenantId` on integration events and outbox rows. In the access token only (not the ID token or userinfo) |
| `principal_type` | JSON **string**, single value, exactly `user` or `service`. Always emitted by a hardcoded-claim mapper that only Cotejo/admins configure (sections 3 and 4). Tells a person's token from a machine token |
| `roles` | Flat, multivalued string array of the `cotejo-api` client roles (section 4); the Api sets `RoleClaimType = "roles"` |
| `sub` | The Keycloak user id (for a machine client, its service-account user). Treated as **Personal** data |
| `azp` | The client id. Machine client ids are random and carry no tenant id (section 3) |
| Other claims | `email`, `name`, `preferred_username` may be present; the Api does not depend on them and treats them as Personal |

Claim outcomes, evaluated after the token itself is valid, in this order:

| Case | Result |
|---|---|
| Token missing, expired, bad signature, wrong issuer or wrong audience | 401 ProblemDetails, `code` = `auth.unauthenticated`, `WWW-Authenticate: Bearer` |
| `tenant_id` missing | 403, `code` = `auth.tenant_missing` |
| `tenant_id` malformed, `Guid.Empty`, non-string, or several values (array or repeated claim) | 403, `code` = `auth.tenant_invalid` |
| `principal_type` missing, not exactly one of `user`/`service`, or inconsistent with `roles` (a `service` token with any role other than `integration`, or with no `integration`; a `user` token with `integration`) | 403, `code` = `auth.principal_invalid` |
| Otherwise | Tenant and principal type resolved; the endpoint's role requirement then applies (403, `code` = `auth.forbidden`, when it fails) |

Fail closed: a request to a protected endpoint never reaches a mediator handler without a resolved tenant
and principal type. 401/403 bodies never echo the token, any claim value or the reason a token failed
(`IncludeErrorDetails = false`). The Api never accepts a tenant id from the request (route, header, query
or body) as the caller's tenant; the caller's tenant always comes from the token.

### 3. Machine clients (service-to-service)

Each tenant may own several API credentials. Each credential is one Keycloak client:

- **Confidential client**, client-credentials grant only: service account enabled; standard flow, implicit
  flow and direct access grants disabled; no refresh token for client credentials (Keycloak default).
- **Client id**: random, prefixed `cotejo-int-` (e.g. `cotejo-int-<random>`), with **no tenant id or tenant
  name in it**, because the client id reaches `azp`, Keycloak events and logs. The client is marked with a
  client attribute (e.g. `cotejo.managed = true`) so Cotejo only ever touches clients it created.
- **Mappers on the client itself** (dedicated client scope), set only by Cotejo through the provisioner
  (section 5) or by a realm admin:
  - Hardcoded claim `tenant_id` = the tenant GUID (string, access token only);
  - Hardcoded claim `principal_type` = `service`;
  - Audience `cotejo-api`;
  - the `roles` mapper (section 4).
- **Role**: the client's service-account user gets the `cotejo-api` client role `integration` and no other
  `cotejo-api` role. If assigning that role mapping needs more than the provisioner's permissions (Keycloak
  guards user role mappings with `manage-users`; **to verify** on the pinned version), the client gets a
  **Hardcoded Role** mapper for `cotejo-api.integration` instead, and the `roles` mapper must emit it (also
  to verify by test). `manage-users` is **not** granted to the provisioner in either case.
  (Amendment 1, A3, makes the Hardcoded Role mapper the primary mechanism.)
- Machine clients never get the user client scope `cotejo-user` (section 4), so a machine token can never
  carry both a user-attribute and a hardcoded `tenant_id` (which would be a two-value claim, rejected anyway).
- **Self-service** (Cotejo endpoints, built by later tasks): only a `user` principal with role
  `tenant-admin` may create, list, rotate the secret of, or delete its tenant's credentials. The tenant is
  taken from the caller's token, never from the request. The secret is returned once, on creation or
  rotation, and is never logged, traced or stored by Cotejo. The per-tenant limit is set by Amendment 1 (A6).

### 4. Roles and how the Api tells people from machines

Client roles of `cotejo-api`, emitted in the `roles` claim. In v1 a person has their roles in their one
tenant; every permission below is scoped to the token's tenant.

| Role | Principal | May do (high level) |
|---|---|---|
| `viewer` | user | Read the tenant's data: reconciliation results, divergences, reports, dashboards, closed periods |
| `analyst` | user | Everything `viewer` may, plus day-to-day work: import files, run and re-run reconciliations, assign and resolve divergences, propose adjustments |
| `tenant-admin` | user | Everything `analyst` may, plus the tenant's configuration: contracts and fee tables, tolerances, closing and reopening periods, and managing the tenant's API credentials (section 3) |
| `integration` | service | Machine-to-machine ingestion only: submit webhooks, files and other ingestion payloads, and read their processing status. Never configuration, closing, credential management or human workflows |

- The roles are not hierarchical in Keycloak: a user who should have `analyst` rights is given `analyst`
  (composites may be used in the realm, e.g. `tenant-admin` includes `analyst` includes `viewer`; the Api
  policies check the role they need).
- There is no cross-tenant or platform-operator role in v1; Cotejo staff administer Keycloak directly.
- **People vs machines**: the Api reads `principal_type` (section 2) and does not infer it from
  Keycloak-specific details (`service-account-*` usernames, `client_id` claims). The `user` value comes from a
  hardcoded-claim mapper in the client scope **`cotejo-user`**, which also holds the user-attribute `tenant_id`
  mapper, the `roles` mapper and the `cotejo-api` audience mapper, and is a default scope only of the
  person-facing clients (section 6). Endpoints meant for people require `principal_type = user`; ingestion
  endpoints for machines require role `integration` (which implies `service`). The principal type is also what
  the audit trail records as the actor kind.

### 5. Provisioner service account (least privilege)

- Cotejo manages tenant machine clients through one confidential client, **`cotejo-provisioner`**, in realm
  `cotejo`, with client-credentials only (service account enabled, all other flows disabled).
- Its service account has exactly two roles of the built-in `realm-management` client: **`view-clients`** and
  **`manage-clients`**. Nothing else: no `manage-users`, `manage-realm`, `view-users` or realm-admin role.
- Its secret is an Aspire secret parameter in the AppHost (user-secrets), passed to the Api as configuration;
  never committed, logged or traced. The Api calls the Keycloak Admin REST API with it.
- `manage-clients` lets the holder change **any** client of the realm, including `cotejo-api`, the
  person-facing clients and itself. Mitigations: the Api code only creates, reads, updates or deletes clients
  marked `cotejo.managed = true` with the `cotejo-int-` prefix, and only sets the mappers of section 3; Keycloak
  admin events are enabled in the realm; the secret is rotated on suspicion. Where the provisioner code lives
  is decided by Amendment 1 (A1).

### 6. Sign-in flows and realm as code

| Client | Type | Flows | Where it exists |
|---|---|---|---|
| `cotejo-web` | Public | Authorization code + **PKCE (S256 required)**; exact redirect URIs; refresh tokens allowed | Every environment (future front end; in Development with localhost redirect URIs) |
| `cotejo-dev` | Public | Authorization code + PKCE (Swagger UI in Development, redirect `/swagger/oauth2-redirect.html`) **and direct access grants** (password grant for scripts and automated tests) | **Only** in the Development realm file, used in Development and tests |
| `cotejo-int-*` | Confidential | Client credentials | Created at run time by the provisioner (plus one Development seed client, Amendment 1 A2) |
| `cotejo-provisioner` | Confidential | Client credentials | Every environment |
| `cotejo-api` | Resource (bearer only) | None: it never obtains tokens | Every environment |

- **Implicit flow is disabled on every client.** Direct access grants are disabled on every client except
  `cotejo-dev`. Device authorization, CIBA and token exchange are not enabled.
- `cotejo-web` and `cotejo-dev` have `cotejo-user` (section 4) as a default client scope.
- The Development realm file lives under `src/Cotejo.AppHost/Keycloak/` and is imported by `WithRealmImport`.
  It contains realm `cotejo`, the clients above, the `cotejo-user` scope, the `cotejo-api` roles, the
  user-profile declaration of `tenant_id`, and two seed tenants with dev users of each person role: tenant A
  uses `00000000-5eed-0000-0000-000000000001` (the existing seed GUID), tenant B a second fixed `5eed` GUID.
- Dev users' passwords and seed client secrets are fixed, committed, Development-only values, marked as such;
  the file is never imported outside Development. If the pinned Keycloak supports environment placeholders in
  import files (**to verify**), the provisioner secret comes from the AppHost parameter instead of the file.
- `tenant_id` for people is a user attribute declared in the realm's user profile with `view` and `edit`
  permission for **admin only**. A user must never be able to set or change their own `tenant_id` (account
  console, registration or account REST API): that would be a cross-tenant escalation. Self-registration is
  disabled.

### 7. Tenant ids: source of truth

- Keycloak is the source of truth for tenant ids. A new tenant's GUID (UUID v7) is chosen when the tenant is
  onboarded and written to Keycloak (users' `tenant_id` attribute, and the `tenant_id` mapper of every machine
  client of that tenant). In v1 Keycloak has no tenant entity of its own; the set of tenants is the set of
  these values (Organizations, section 8, adds one).
- Later the `Tenancy` module's `Tenant` aggregate mirrors Keycloak, and the Api (or a request pipeline step)
  rejects a token whose `tenant_id` is not an active `Tenant`, with a cached lookup. Until that aggregate
  exists the token alone is enough. That check and the mirroring path (events or Admin API sync) are decided by
  the Tenancy tasks; ADR-0012 keeps the tenant-resolution seam ready for it.

### 8. Migration path to Organizations

If users must belong to several tenants, or tenants bring their own IdPs, the realm moves to Keycloak
Organizations: one organization per tenant carrying the tenant GUID as an attribute, and the login selects one
organization. A mapper then emits the selected organization's GUID as the same single-string `tenant_id`, so
the Api contract (section 2) does not change; only the realm, mappers and the front end's tenant selection do.
Machine clients are unaffected.

### 9. Validation in the Api

- `Cotejo.Api` validates tokens with **`Microsoft.AspNetCore.Authentication.JwtBearer`** (MIT, part of
  ASP.NET Core, pinned on the same 10.0.x patch as the other Microsoft pins), referenced **only** by
  `Cotejo.Api`. Authority, audience and `RequireHttpsMetadata` come from configuration (`Authentication`
  section); `RequireHttpsMetadata` may be `false` only in Development; startup fails outside Development
  when the authority or audience is missing (options validated on start).
- **`Aspire.Keycloak.Authentication` is not used.** It would put an `Aspire.*` client integration in
  `Cotejo.Api`, which ADR-0004 rule 3 reserves for infrastructure projects, and it only adds
  service-discovery resolution of the authority, which the AppHost supplies as an environment variable built
  from the Keycloak endpoint.
- `Microsoft.IdentityModel` PII logging stays off (`IdentityModelEventSource.ShowPII` and
  `LogCompleteSecurityArtifact` are never set to `true`, Development included).
- Authorization: a fallback policy requires an authenticated principal with a resolved tenant and principal
  type (section 2); the anonymous allow-list is explicit (`/health`, `/alive`, `/openapi/v1.json`,
  `/swagger/*`, all Development-only per ADR-0009 and the health mapping). The edge maps the 401/403 cases to
  ProblemDetails itself; no new `ErrorKind` is added to ADR-0002 for authentication.

### 10. Data isolation (direction for ADR-0012)

The EF Core isolation guard is built now (not deferred). Its design (tenant context in
`Cotejo.Application.Abstractions`, named query filters on tenant-owned entities, save-time check, explicit
bypass for system work, compatibility with DbContext pooling, outbox tenant check) is recorded in ADR-0012,
which builds on the `tenant_id` contract here.

### 11. New dependencies

| Package / image | Licence | Where | Note |
|---|---|---|---|
| `Aspire.Hosting.Keycloak` | MIT | `Cotejo.AppHost` only | **A prerelease is accepted** (AppHost only: local orchestration, never ships); pinned exactly, version recorded in an ADR-0005 implementation note |
| Keycloak container image | Apache-2.0 | AppHost and test fixtures | Tag per section 1 |
| `Microsoft.AspNetCore.Authentication.JwtBearer` 10.0.x | MIT | `Cotejo.Api` only | Section 9 |
| `Testcontainers.Keycloak` | MIT | `*.IntegrationTests` only | Covered by ADR-0005's Testcontainers acceptance; version recorded in an ADR-0005 note |
| `Aspire.Keycloak.Authentication` | MIT | **Nowhere** | Rejected (section 9) |

The Keycloak Admin REST API client used by the provisioner is decided in ADR-0013 (plain typed `HttpClient`,
no Keycloak client library).

## Alternatives considered

- **Realm per tenant (A)**: best isolation, but multi-issuer validation in the Api, realm provisioning per
  customer, and per-realm machine clients. Rejected; revisit only for a hard requirement of separate keys per
  tenant.
- **Organizations from day one (C)**: needed only for multi-tenant users or per-tenant SSO, neither of which
  v1 has; more moving parts. Kept as the migration path (section 8).
- **Tenant from the request (header, sub-domain, route) checked against the token**: a second source of truth;
  rejected while a token carries exactly one tenant.
- **Telling machines from people by Keycloak details** (`service-account-` usernames, `client_id`/`clientId`
  claims, absence of `email`): couples the Api to Keycloak internals that change between versions; rejected in
  favour of the explicit `principal_type` claim.
- **Tenant id in the machine client id** (e.g. `tenant-<tenantId>-<label>`): easy to read and to filter, but
  leaks a Financial identifier (and a possibly personal label) into `azp`, Keycloak events and logs; rejected.
- **Granting the provisioner `realm-admin` or `manage-users`**: simpler role assignment, but a leaked secret
  would expose every user; rejected (section 5).
- **Implicit flow or password grant for the front end**: deprecated by OAuth 2.1 and unsafe in browsers;
  rejected. The password grant survives only on `cotejo-dev` in Development and tests.
- **`Aspire.Keycloak.Authentication`** in the Api: rejected (section 9).

## Consequences

- Keycloak becomes part of the local stack; the human may add an "Identity: Keycloak" entry to `## Stack` in
  `.devflow/config.md`.
- ADR-0005 gets implementation notes for `Aspire.Hosting.Keycloak` (version, prerelease, image tag),
  `Microsoft.AspNetCore.Authentication.JwtBearer` and `Testcontainers.Keycloak`.
- Architecture tests: `Microsoft.AspNetCore.Authentication.*` only in `Cotejo.Api`; `Aspire.Hosting.Keycloak`
  only in `Cotejo.AppHost`; `Aspire.Keycloak.Authentication` nowhere.
- Every protected endpoint requires a resolved `tenant_id` and `principal_type`; endpoints declare a role
  policy (`viewer`, `analyst`, `tenant-admin` for people, `integration` for machines). QA rejects an endpoint
  without one, other than the anonymous allow-list.
- Service-to-service clients are in scope now: the realm needs the `integration` role and the
  `cotejo-provisioner` client; later tasks build the self-service credential endpoints and the provisioner
  adapter (ADR-0013). Machine tenant ids are as sensitive as user ones: never in client ids, logs or
  ProblemDetails.
- The provisioner's `manage-clients` permission is realm-wide; its secret is a high-value credential and the
  code restricts itself to `cotejo.managed` clients.
- Client credentials created in Development are lost when Keycloak restarts (no volume).
- The tenant context inside Application and the EF Core isolation guard are decided in ADR-0012 and built now.
- The `Tenancy` module will mirror tenant ids from Keycloak and add an "active tenant" check; until then a
  valid token is enough.
- Moving to Organizations later changes only the realm, mappers and front-end tenant selection.
- Production hosting of Keycloak is still undecided and blocks any non-Development deployment with
  authentication.

## Resolved questions (answered by the human on 2026-12-07)

1. **Can one user belong to several tenants?** Not in v1: one login belongs to exactly one tenant. Option B
   for people; Organizations is the documented migration path (section 8); the claim stays stable.
2. **How many tenants, and per-tenant IdPs?** Few to start; no per-tenant IdPs for now. Tenants create their
   own API credentials through Cotejo self-service endpoints (section 3).
3. **What is a tenant?** A customer company.
4. **Source of truth for tenant ids, and check against Tenancy?** Keycloak is the source of truth; later the
   `Tenancy` module's `Tenant` mirrors it and a token's `tenant_id` is checked against an active `Tenant`
   (section 7).
5. **Prerelease `Aspire.Hosting.Keycloak`?** Accepted, AppHost only (section 11).
6. **Role names and service accounts?** Roles chosen by the architect: `viewer`, `analyst`, `tenant-admin`,
   `integration` (section 4). Service-to-service clients are needed now (sections 3 and 5).
7. **Sign-in flows?** Chosen by the architect (section 6): authorization code + PKCE for the front end,
   client credentials for machine clients and the provisioner, direct access grants only on `cotejo-dev` in
   Development and tests, no implicit flow.
8. **EF isolation guard now or later?** Built now (section 10, ADR-0012).

## Amendment 1: machine-client token behaviour (Proposed, 2026-12-07)

- Status: **Proposed** by the architect, within the scope the human delegated in answers 6 and 7; pending
  human confirmation. The credential lifecycle itself (project, Admin API adapter, limit, audit, label) is in
  ADR-0013.

**A1. Where the provisioner code lives.** In a new infrastructure project `Cotejo.Identity` (ADR-0013 section 1).

**A2. Client naming.**
- Machine clients: `cotejo-int-` + 26 lower-case base32 characters from a cryptographic random source
  (130 bits). Cotejo generates the id **before** calling Keycloak, so a create with an unknown outcome can be
  checked by looking that id up (ADR-0013 section 4). The `tenant-<tenantId>-<label>` convention proposed in the
  draft tasks is rejected (see Alternatives).
- The Development seed machine client of tenant A is `cotejo-int-devseed-a`, with a fixed, committed,
  Development-only secret.
- The provisioner keeps the name `cotejo-provisioner`. The name `cotejo-admin` is rejected because it is
  easy to confuse with the `tenant-admin` role and with Keycloak's realm admin.

**A3. Role on machine tokens.** Every machine client gets a **Hardcoded Role** mapper for
`cotejo-api.integration`, so creating a client is one Admin API call and the provisioner never needs
`manage-users`. The `roles` mapper must then emit `integration` in the flat `roles` claim. This is verified by
the token-contract test. If the pinned Keycloak does not do this, use a hardcoded-claim mapper `roles` =
`["integration"]` (JSON type array). Assigning the role to the service-account user is not used.

**A4. Machine access-token lifetime.** Each machine client sets its own access-token lifespan to **300 s**
(client attribute, not inherited from the realm), so a realm-wide change does not lengthen it silently. No
refresh token. The Api's 30 s clock skew applies.

**A5. Rotation and revocation.**
- **Rotation is immediate.** Regenerating the secret makes the old secret fail at the token endpoint at once
  (`invalid_client`). There is no overlap window.
- **Revocation deletes the Keycloak client.** It is not merely disabled.
- **Live tokens are not revoked.** The Api validates JWTs offline (no introspection), so an access token issued
  before a rotation or revocation stays valid until its `exp`: at most 300 s + 30 s skew. This is accepted and
  documented for tenants. If faster cut-off is ever needed, the option is a short-lived deny-list of client ids
  in Redis checked by the Api (not built).

**A6. Who may call the credential endpoints.** Only `principal_type = user` with role `tenant-admin`. Machine
tokens get 403 `auth.forbidden`, even with a valid tenant. A credential can never create or rotate credentials.

**A7. Ownership.** A client belongs to a tenant only if:
- its client id has the `cotejo-int-` prefix;
- its `cotejo.managed` attribute is `true`;
- its hardcoded `tenant_id` mapper value equals the caller's tenant.

Any other client is reported as **not found**, never forbidden, so that its existence is not revealed. That
includes `cotejo-api`, `cotejo-provisioner`, `cotejo-web`, `cotejo-dev` and other tenants' clients. The mapper
value is written once at creation and never updated.
