# Local authentication

How to start Keycloak locally, get an access token for a seed tenant and call the Api, add a tenant to the
Development realm, and what the Api does with the token. The rules come from
[ADR-0011](adr/0011-keycloak-tenant-model-and-token-contract.md) (realm and token contract),
[ADR-0012](adr/0012-tenant-context-and-data-isolation.md) (tenant context and isolation guard),
[ADR-0013](adr/0013-self-service-api-credentials.md) (machine credentials; see also
[API credentials](api-credentials.md)), [ADR-0014](adr/0014-tenant-onboarding-and-platform-principal.md)
(platform principal, active-tenant check) and [ADR-0010](adr/0010-logging-and-telemetry-conventions.md) (never log
tokens). Draft: review before using it outside the team. Production Keycloak hosting and the UI login flow are not
covered (no decision exists for either).

Everything here is Development only: the realm file holds public, fixed passwords and secrets.

## Summary

- Run the AppHost (`dotnet run --project src/Cotejo.AppHost`). It starts Keycloak 26.8 with the realm `cotejo`
  imported from `src/Cotejo.AppHost/Keycloak/cotejo-realm.json`, Mailpit, and the `api`.
- Before the first run, set three secret parameters with `dotnet user-secrets` (section 1). They have no generated
  default.
- Keycloak is HTTPS only, on a random port. Use the URL the dashboard shows for the `keycloak` resource, not the
  port Docker shows (section 3, "Issuer must match").
- Seed users: `{viewer,analyst,tenant-admin}-{a,b}`, all with the password `DEV-ONLY-not-a-secret`, token from the client
  `cotejo-dev`.
- The token contract is `tenant_id` + `principal_type` + `roles` + audience `cotejo-api`. The tenant always comes
  from the token and must belong to an active `Tenant` row.
- A token cannot be revoked: it lives until `exp` (about 330 s with clock skew).
- Self-service machine credentials (create, rotate, revoke) have their own guide: [API credentials](api-credentials.md).

## 1. Start Keycloak and find the admin credentials

Prerequisite: a container runtime (Docker or compatible), as in [observability](observability.md).

Set the three secret parameters once (user-secrets of `Cotejo.AppHost`; use your own values, never commit them):

```
dotnet user-secrets set "Parameters:keycloak-admin-password" "<your admin password>" --project src/Cotejo.AppHost
dotnet user-secrets set "Parameters:cotejo-provisioner-secret" "<any value>" --project src/Cotejo.AppHost
dotnet user-secrets set "Parameters:cotejo-onboarding-secret" "<any value>" --project src/Cotejo.AppHost
```

Then:

```
dotnet run --project src/Cotejo.AppHost
```

| Question | Answer |
|---|---|
| Where is the Keycloak admin password? | It is the value you gave `Parameters:keycloak-admin-password`. It is not generated, so a clean checkout has none: `dotnet user-secrets list --project src/Cotejo.AppHost` shows what you set. If a parameter is missing, the Aspire dashboard blocks on a "Missing parameter values" prompt where you can type it (the dashboard URL and login token are printed in the console, see observability section 1). Never put the value in a committed file |
| Admin user name | `admin` (`KC_BOOTSTRAP_ADMIN_USERNAME`, the Aspire default; verified in the container environment) |
| Where is the admin console? | `<keycloak url>/admin`, realm `master` (log in with `admin` and the password above). The `cotejo` realm is the one with the seed users |
| What are the other two secrets for? | `cotejo-provisioner` and `cotejo-onboarding` are the clients the Api uses to call the Keycloak Admin API (ADR-0013, ADR-0014). The AppHost injects them into the realm import and the Api; you never use them yourself |
| Do I need them in the environment instead? | For a run without user-secrets (a headless shell, CI) pass them as environment variables of the AppHost: `Parameters__keycloak-admin-password`, `Parameters__cotejo-provisioner-secret`, `Parameters__cotejo-onboarding-secret`. A hyphenated name cannot be a prefix assignment in bash, use `env "Parameters__keycloak-admin-password=..." dotnet run ...` |

Notes:

- The realm file is imported only when the AppHost runs in `Development` (the default launch profiles set it). Keycloak
  has no data volume: every restart re-imports the file, so changes made in the admin console, users, keys and
  machine clients created at run time are lost (ADR-0011 section 1).
- Stopping the AppHost abruptly (for example killing its process) can leave the containers (`keycloak`, `postgres`,
  `cache`, `messaging`, `mailpit`, ...) running. List them with `docker ps` and remove them with `docker rm -f <name>`
  before the next run.
- Keycloak takes tens of seconds to be ready. The `api` waits for it.

## 2. Seed data

All of it comes from the realm file and the Development seeder `TenancyDevelopmentSeeder` (the seeder inserts the
two tenants as `Active` in `tenancy.tenants`, so the active-tenant check of section 5 passes).

| Tenant | `tenant_id` | Users (password `DEV-ONLY-not-a-secret` for all) | Roles |
|---|---|---|---|
| A (Dev Seed Tenant A Ltda) | `00000000-5eed-0000-0000-000000000001` | `viewer-a` | `viewer` |
| | | `analyst-a` | `analyst` (includes `viewer`) |
| | | `tenant-admin-a` | `tenant-admin` (includes `analyst`, `viewer`) |
| B (Dev Seed Tenant B Ltda) | `00000000-5eed-0000-0000-000000000002` | `viewer-b`, `analyst-b`, `tenant-admin-b` | same as above |

Clients of the realm (`cotejo-api` never obtains tokens):

| Client | Type | Use | Principal in the token |
|---|---|---|---|
| `cotejo-web` | Public; authorization code + PKCE (S256); redirect `http://localhost:3000/*` | The future front end. Not used by this doc: the UI login flow is out of scope | `user` |
| `cotejo-dev` | Public; authorization code + PKCE and **direct access grants** (password grant) | Scripts and tests: get a person's token with a user name and password. Development realm only (ADR-0011 section 6) | `user` |
| `cotejo-int-<random>` | Confidential; client credentials | Machine clients of a tenant, created at run time through `POST /api/v1/api-credentials` (section 3). There is **no seed machine client yet**: ADR-0011 Amendment 1 names `cotejo-int-devseed-a`, but it is not in the realm file (issue #127 is open) | `service` |
| `cotejo-backoffice-dev` | Confidential; client credentials; secret `DEV-ONLY-backoffice-dev-secret` | Back-office / platform calls under `/api/v1/platform` (ADR-0014). No `tenant_id` | `platform` |
| `cotejo-provisioner`, `cotejo-onboarding` | Confidential; client credentials | Used by the Api against the Keycloak Admin API only; their tokens are not for the Api | not applicable |

## 3. Get a token and call the Api

Find two URLs on the **Resources** page of the Aspire dashboard (their ports change on every run):

- `keycloak`: the **https** endpoint, for example `https://localhost:57588`;
- `api`: the **https** endpoint, for example `https://localhost:17658`.

The certificates are the ASP.NET Core development certificate (Aspire trusts it), so `curl` needs `-k` unless you have
trusted it for your tooling.

```bash
KC=https://localhost:57588     # keycloak endpoint from the dashboard
API=https://localhost:17658    # api endpoint from the dashboard

# Token of a person of tenant A. Swap the user for tenant-admin-b to get tenant B.
get_token() {
  curl -sk -X POST "$KC/realms/cotejo/protocol/openid-connect/token" \
    -d grant_type=password -d client_id=cotejo-dev \
    -d "username=$1" -d "password=DEV-ONLY-not-a-secret" \
  | sed -E 's/.*"access_token":"([^"]+)".*/\1/'
}

TOKEN_A=$(get_token tenant-admin-a)
TOKEN_B=$(get_token tenant-admin-b)

# An authenticated endpoint: list the API credentials of the caller's tenant (needs a user with tenant-admin).
curl -sk -i -H "Authorization: Bearer $TOKEN_A" "$API/api/v1/api-credentials"   # 200 []
curl -sk -i -H "Authorization: Bearer $TOKEN_B" "$API/api/v1/api-credentials"   # 200 [] (tenant B's list)
```

Expected: `200` with `[]` for both tenants (nothing created yet). `viewer-a` or `analyst-a` get `403` with `code`
`auth.forbidden` on this endpoint (a role problem, not a token problem); no token gets `401` `auth.unauthenticated`.
Today `/api/v1/api-credentials` is the only endpoint a tenant token can call (plus the platform endpoints below), so it
is the one to use as a smoke test. Each token is meant for a short session: do not echo it (section 6).

### Platform (back-office) token

```bash
get_platform_token() {
  curl -sk -X POST "$KC/realms/cotejo/protocol/openid-connect/token" \
    -d grant_type=client_credentials -d client_id=cotejo-backoffice-dev \
    -d "client_secret=DEV-ONLY-backoffice-dev-secret" \
  | sed -E 's/.*"access_token":"([^"]+)".*/\1/'
}
PLATFORM=$(get_platform_token)
curl -sk -H "Authorization: Bearer $PLATFORM" "$API/api/v1/platform/tenants"   # 200, lists tenants A and B as active
```

A platform token on a tenant endpoint, or a tenant token on `/api/v1/platform/*`, is `403 auth.forbidden`.

### Machine token of a tenant

The full lifecycle (create, use, rotate, revoke), the secret rules, `cotejo-provisioner` and the limits are in
[API credentials](api-credentials.md), with a runnable script (`docs/examples/api-credentials.sh`). The short form:

```bash
# 1. As tenant-admin of the tenant, create a credential. The secret is returned once.
curl -sk -X POST "$API/api/v1/api-credentials" -H "Authorization: Bearer $TOKEN_A" \
  -H "Content-Type: application/json" -d '{"label":"local test"}'
# 2. Token of that client
curl -sk -X POST "$KC/realms/cotejo/protocol/openid-connect/token" \
  -d grant_type=client_credentials -d client_id=<clientId> --data-urlencode "client_secret=<clientSecret>"
```

**Known gap (observed on 2026-12-14, not fixed here):** the token of a client created this way carries `tenant_id`,
`principal_type=service` and the audience, but no `roles` claim, so the Api answers `403 auth.principal_invalid` on any
tenant endpoint (a `service` token must carry `integration`). ADR-0011 Amendment 1 A3 expects the Hardcoded Role mapper
to emit `integration` into `roles`; the live token shows it does not. No `integration` endpoint exists yet either, so
nothing is blocked today. Issue #127 (seed machine client and the `roles` assertion) is the place to fix it; do not rely
on machine tokens until then.

### Issuer must match

The Api accepts only tokens whose `iss` is exactly its configured authority (`Authentication__Authority`, set by the
AppHost to `<keycloak endpoint>/realms/cotejo`; the AppHost names that endpoint `http`, but Keycloak serves it over HTTPS). Keycloak (started with `start-dev`, no `KC_HOSTNAME`) builds `iss`
from the host and port of the request that got the token. The Docker port mapping of the Keycloak container is a
different port from the dashboard endpoint, so a token requested there gets another issuer and the Api answers
`401 auth.unauthenticated` (observed). Always request tokens from the URL the dashboard shows for `keycloak`.

## 4. The claim contract

The Api depends on these access-token claims, not on how Keycloak models tenants (ADR-0011 section 2, amended by
ADR-0014 section 1).

| Claim | Value |
|---|---|
| `iss` | Exactly `<keycloak url>/realms/cotejo` (the one trusted issuer) |
| `aud` | Must contain `cotejo-api` |
| `exp`, `nbf` | Validated, with 30 s clock skew. Realm access-token lifespan is 300 s |
| Signature | Asymmetric (RSA / ECDSA families), checked against the realm keys |
| `tenant_id` | One JSON string, canonical lower-case GUID (`D` format), never `00000000-0000-0000-0000-000000000000`. Present for `user` and `service`; **absent** for `platform` |
| `principal_type` | One string, exactly `user`, `service` or `platform` |
| `roles` | Flat string array of the `cotejo-api` client roles: `viewer`, `analyst`, `tenant-admin` (people), `integration` (machines), `platform-admin` (back office) |
| `sub` | Required, one value. Personal data |
| `azp` | The client id. Machine client ids are random (`cotejo-int-` + 26 characters) and carry no tenant id |

`principal_type` ties the token to who may use it:

| `principal_type` | Who | Must have | Must not have |
|---|---|---|---|
| `user` | A person, through `cotejo-web` or `cotejo-dev` | One valid `tenant_id` | `integration` or `platform-admin` |
| `service` | A tenant's machine client (`cotejo-int-*`) | One valid `tenant_id`; role `integration` and no other | Any human role |
| `platform` | A back-office system (`cotejo-backoffice-*`) | Role `platform-admin` and no other; no `tenant_id` | Any `tenant_id` claim, even empty |

Roles are composite in the realm: `tenant-admin` includes `analyst`, which includes `viewer`.

Source of the claims in the realm file: the client scope `cotejo-user` (default scope of `cotejo-web` and `cotejo-dev`)
maps the user attribute `tenant_id`, a hardcoded `principal_type=user`, the `roles` and the audience. Machine and
back-office clients carry their own hardcoded mappers. The `tenant_id` user attribute is editable by realm admins
only, so a user can never change their own tenant.

## 5. The isolation guard

What happens to a request, in order (`src/Cotejo.Api/Authentication`):

| Step | Failure | Response |
|---|---|---|
| Token missing, expired, bad signature, wrong issuer or audience | | `401`, `code` `auth.unauthenticated`, `WWW-Authenticate: Bearer` |
| `principal_type` missing, repeated, or not `user`/`service`/`platform`; no `sub`; roles inconsistent with the type | | `403 auth.principal_invalid` |
| `tenant_id` missing (user or service) | | `403 auth.tenant_missing` |
| `tenant_id` malformed, empty GUID, not a string, or several values | | `403 auth.tenant_invalid` |
| Valid token, but the endpoint's role or principal kind is not met (a viewer on a tenant-admin endpoint, a platform token on a tenant endpoint, a tenant token on `/api/v1/platform`) | | `403 auth.forbidden` |
| The token's tenant is not an `Active` `Tenant` row (unknown, `Pending` or `Suspended`), for `user` and `service` tokens | | `403 auth.tenant_inactive` |
| The tenant registry cannot be read (database down) | | `503 auth.tenant_registry_unavailable` (fails closed, not cached) |

- The check order is `principal_type` first, then the claims that type requires (ADR-0014 section 1). 401/403 bodies
  never echo the token, a claim value, the tenant id or why a token failed.
- **The tenant comes only from the token.** A route, header, query or body value is never the caller's tenant.
  Endpoints refuse unexpected query strings and body members with `400`.
- **Fail closed.** The fallback policy protects every route (unknown routes included). Only `/health`, `/alive`,
  `/openapi/v1.json` and `/swagger/*`, all Development-only, are anonymous. A request never reaches a handler without
  a resolved tenant (or, for `platform`, a resolved actor and no tenant context).
- **Active-tenant check and cache.** The verification is cached per Api instance in memory: an `Active` answer for
  **30 s**, an unknown/`Pending`/`Suspended` answer for **5 s**. A suspension (`POST /api/v1/platform/tenants/{id}/suspend`)
  therefore takes effect within 30 s on each instance, with no signal between instances. `platform` tokens skip the check.
  Verified live: suspending tenant B gave `403 auth.tenant_inactive` for its users and reactivating restored `200`.
- **Data isolation.** Once the tenant is resolved, it is set once per request scope (`ITenantContext`); reading it
  without a tenant throws. Tenant-owned EF Core entities get a query filter and a save-time check (ADR-0012). A platform
  request has an actor and no tenant context.

## 6. Never log tokens or claims

Treat an access token as a password for its lifetime. The logging rules are in ADR-0010 section 10 (and the review checklist at
the end of that ADR):

- Never log, trace, tag or put in a scope: tokens, `Authorization` and cookie headers, secrets, connection strings,
  request/response bodies.
- Claim values are data too: `tenant_id` is classified **Financial** and `sub`, `email`, `name` are **Personal**. They
  never go into a log, a span or metric tag, a log scope or a ProblemDetails. If a log parameter must carry one, mark it
  with `[Financial]` / `[Personal]` (`Cotejo.Application.Abstractions.Telemetry`), which the Api erases in every
  environment, and never rely on that for traces or metrics.
- Project rule (not in ADR-0010): never turn on `Microsoft.IdentityModel` PII (`IdentityModelEventSource.ShowPII`, `LogCompleteSecurityArtifact`) in any
  environment, Development included. The Api sets `IncludeErrorDetails = false`.
- Log with `[LoggerMessage]` only; `CA1848`, `CA2254` and `CA1727` are build errors in `src/`
  ([observability](observability.md) section 4).
- Do not paste a token, a client secret or `DEV-ONLY` values into issues, pull requests or chat. If a real secret
  (anything outside the committed `DEV-ONLY` values) is exposed, treat it as compromised, rotate it and tell Security.
- In scripts, keep the token in a shell variable as above; do not `echo` it, enable `set -x` or write it to a file you
  commit. Decoding a token for debugging stays on your machine.

## 7. Revocation window: tokens stay valid until `exp`

The Api validates tokens locally (signature, issuer, audience, `exp`); it never asks Keycloak whether the user or client
still exists or is enabled. So:

- Realm access-token lifespan is **300 s**; machine and back-office clients set 300 s on the client. The Api accepts
  **30 s** of clock skew. A token can be used for up to about **330 s** after it was issued, even if the user is
  disabled, the client is deleted or its secret rotated in the meantime. New tokens cannot be obtained.
- The one exception is a tenant suspension, which is checked on every request against the cached tenant status (30 s
  at most per instance, section 5).
- There is no refresh token for client-credentials grants. `cotejo-web` may receive refresh tokens (not used here).
- Faster cut-off would need a deny-list; it is not built (ADR-0011 Amendment 1 A5). See
  [API credentials](api-credentials.md) for rotation and revoke.

## 8. Add a tenant to the realm import file

A seed tenant needs two things: users in Keycloak (the realm file) and an `Active` row in `tenancy.tenants` (the
Development seeder). Without the row, its tokens get `403 auth.tenant_inactive`. This section is derived from the
files and the ADRs; adding a third tenant was not run as part of this doc.

1. **Pick a fixed GUID** in the same `5eed` family, for example `00000000-5eed-0000-0000-000000000003` (lower-case,
   `D` format, not all zeros).
2. **Add users** to the `users` array of `src/Cotejo.AppHost/Keycloak/cotejo-realm.json`, copying the `viewer-a` block:
   - a unique `username` and `email`;
   - `attributes.tenant_id` = the GUID, as a one-element array;
   - a credential of type `password`, `temporary: false`, with the shared `DEV-ONLY-not-a-secret` value;
   - `clientRoles.cotejo-api` = one of `viewer`, `analyst`, `tenant-admin`.

   Do not add `integration` or `platform-admin` to a user. Do not add a `tenant_id` mapper on any client: only the
   `cotejo-user` scope maps the user attribute, and the realm file test (`KeycloakRealmFileTests`) asserts the clients.
3. **Add the tenant row.** Add a third insert to `TenancyDevelopmentSeeder` (`src/Cotejo.Data/Tenancy`) with a valid
   fake CNPJ (the CNPJ is unique). The seeder runs only in Development when `Database:SeedOnStartup` is true (it is in
   `appsettings.Development.json`).
4. **Restart the AppHost.** There is no volume, so the file is re-imported from scratch. Get a token as in section 3 and
   check that `tenant_id` in it is your GUID (decode the payload on your machine; do not paste it anywhere).

Alternative at run time: onboard a tenant through the platform API (`POST /api/v1/platform/tenants`, platform token,
required `Idempotency-Key` header, body `legalName`, `cnpj`, `adminEmail`, `adminFirstName`, `adminLastName`). It creates
the tenant, the Keycloak admin user and an invite e-mail that Mailpit catches (its web UI is the `mailpit` http endpoint
in the dashboard). Its Keycloak user is lost on restart (no volume), so the realm file is the durable way to keep local
users. This endpoint was read from code, not run, for this doc.

Other platform calls (all under the `platform` token, verified for list and suspend/reactivate): `GET
/api/v1/platform/tenants?page=&pageSize=`, `POST .../{id}/suspend`, `.../reactivate`, `.../abandon-onboarding`,
`.../resend-invite`.

## 9. If the Api runs in a container: the `KC_HOSTNAME` issuer risk

Today the Api runs as a host process, and Keycloak is reached at `https://localhost:<port>` by both the client that
gets the token and the Api that validates it, so the `iss` matches. If you containerize the Api, it would reach
Keycloak by another address (for example `http://keycloak:8080` inside the Docker network) while a client on the host
uses `https://localhost:<port>`. Without `KC_HOSTNAME`, Keycloak derives `iss` from the request address, so the two
sides see different issuers, and either the Api rejects every token (`401 auth.unauthenticated`: `ValidIssuer` is the
configured authority, exactly) or its metadata discovery fails.

To avoid it: set `KC_HOSTNAME` (and `KC_HOSTNAME_BACKCHANNEL_DYNAMIC` only if you understand the trade-off, see the
Keycloak hostname guide) on the Keycloak container to one public URL, make clients request tokens from that URL, and
set `Authentication__Authority` to `<that URL>/realms/cotejo`. Do not "fix" it by disabling issuer validation.

This is a risk analysis from how Keycloak and the Api behave (the issuer-follows-request-address part was observed, see
section 3); a containerized Api was not run for this doc, and the AppHost does not set `KC_HOSTNAME` today.

## 10. Troubleshooting

| Symptom | Cause |
|---|---|
| Dashboard shows "Missing parameter values", `api` or `keycloak` never starts | A `Parameters:` secret is not set (section 1) |
| Token request returns `invalid_grant` | Wrong user or password, or Keycloak was restarted and the realm re-imported (use the seed values) |
| `401 auth.unauthenticated` with a fresh token | Token requested from another Keycloak address than the `keycloak` endpoint of the dashboard (section 3), expired token, or the Api could not reach Keycloak |
| `403 auth.principal_invalid` | Token not from a client with the contract's mappers (for instance a token of `cotejo-provisioner`), or the machine-token gap of section 3 |
| `403 auth.tenant_inactive` | The tenant has no `Active` row (not seeded, `Pending` or suspended); wait up to the 5 s / 30 s cache TTL after a change |
| `403 auth.forbidden` on `/api/v1/api-credentials` | The user is not `tenant-admin`, or the token is a `service` or `platform` token |
| Port in use or containers from an earlier run | `docker ps`, then `docker rm -f` the leftovers |
