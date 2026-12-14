# API credentials

Self-service machine credentials of a tenant, for tenant admins and developers: how to create, use, rotate and revoke
them, the rules for their secrets, and the limits. The decisions are in
[ADR-0013](adr/0013-self-service-api-credentials.md) (lifecycle, limit, audit) and
[ADR-0011](adr/0011-keycloak-tenant-model-and-token-contract.md) (token contract, provisioner). Local setup and the
token contract are in [Local authentication](authentication.md). Draft: review before using it outside the team.

Everything runnable here is Development only (seed users with public passwords). A production runbook and
customer-facing guides are not covered.

## Summary

- A tenant admin (a `user` token with role `tenant-admin`) creates up to **10** credentials per tenant. Each is a
  Keycloak confidential client `cotejo-int-<26 characters>` plus a secret.
- The secret is shown **once**: in the create or rotate response. Lost or leaked: rotate, or revoke and create a new one.
- Rotation is immediate (the old secret fails at once). Revoke deletes the client. A token issued before either stays
  valid for up to about **330 s** (300 s token lifetime + 30 s clock skew).
- Cotejo calls the Keycloak Admin API as the least-privilege client `cotejo-provisioner`. Which clients belong to which
  tenant is enforced in Cotejo code, not by Keycloak (section 4).
- Known gap (issue #127, open): a machine token carries `tenant_id` and `principal_type=service` but no `roles` claim,
  so today the Api answers it `403 auth.principal_invalid` on every endpoint (section 2, step 4).

## 1. Endpoints

All four need a `user` principal with the `tenant-admin` role (ADR-0011 A6). A machine token, `viewer`, `analyst` or a
`platform` token get `403 auth.forbidden` (or `auth.principal_invalid` for the machine token, see the known gap); no
token gets `401 auth.unauthenticated`. The tenant comes only from the token: a query string is refused with `400
api_credentials.parameter_not_allowed`, and so is a body member other than `label` (`400 api_credentials.body_invalid`).
Source: `src/Cotejo.Api/Tenancy/ApiCredentialEndpoints.cs`.

| Endpoint | Body | Success | Notes |
|---|---|---|---|
| `POST /api/v1/api-credentials` | `{"label": "..."}` | `201` `{clientId, clientSecret, createdAt}` | The only response, with rotate, that carries a secret |
| `GET /api/v1/api-credentials` | none | `200` `[{clientId, label, createdAt}]` | Never returns a secret |
| `POST /api/v1/api-credentials/{clientId}/rotate` | none | `200` `{clientId, clientSecret, rotatedAt}` | New secret once; the client id does not change |
| `DELETE /api/v1/api-credentials/{clientId}` | none | `204` | Deletes the credential |

- **Label:** required; 1 to 64 characters after trimming, only ASCII letters, digits, space, `.`, `_` and `-`; else `400
  api_credentials.label_invalid`. It is personal data (do not put a person's name in it): it is returned only by the
  list endpoint, to the owning tenant.
- **Secret responses** (create, rotate) send `Cache-Control: no-store` and `Pragma: no-cache`.
- **Other failures:** `409 api_credentials.limit_reached` on create (section 6); `404 api_credentials.not_found` on
  rotate or revoke (section 5); `503 identity.unavailable` with `Retry-After: 30` when Keycloak cannot be reached, a
  create can then be retried and gets a new client id; `500` for an unexpected identity provider answer
  (for example a misconfigured provisioner). Bodies are `ProblemDetails` with a `code` member.

## 2. End to end example from a clean checkout

Runnable script: [`docs/examples/api-credentials.sh`](examples/api-credentials.sh). The steps below are the same calls
one by one. Validated on 2026-12-14 against a local AppHost run (Keycloak 26.8), with the statuses shown.

### Prerequisites

- .NET SDK from `global.json` and a container runtime (Docker or compatible).
- The three AppHost secret parameters, set once with `dotnet user-secrets` (the exact commands, the headless
  environment-variable alternative and the cleanup of leftover containers are in
  [Local authentication](authentication.md) section 1). A clean checkout has none, so the AppHost blocks until they exist.
- `curl` and bash. No `jq` needed.

### Start the AppHost and find the URLs

```
dotnet run --project src/Cotejo.AppHost
```

On the **Resources** page of the Aspire dashboard (URL and login token in the console) copy the **https** endpoints of
`keycloak` and `api`. Ports change on every run, and the token must be requested from that exact Keycloak URL or the Api
answers `401` ([Local authentication](authentication.md) section 3, "Issuer must match").

```bash
KC=https://localhost:<keycloak port>
API=https://localhost:<api port>
```

To run all the steps at once: `bash docs/examples/api-credentials.sh`. Expected output, in order: `200` (token with
the new secret), `403` (machine token on the Api, known gap), `200` (list), `401` (old secret after rotate), `200`
(new secret), `204` (revoke), `401` (token after revoke), `404` (second revoke).

### Step by step

`-k` accepts the ASP.NET Core development certificate; drop it if your tooling trusts it. Keep tokens and secrets in
variables: do not `echo` them or use `set -x` (section 3).

**1. Get a `tenant-admin` token** (seed user of tenant A, public Development password):

```bash
TOKEN=$(curl -sk -X POST "$KC/realms/cotejo/protocol/openid-connect/token" \
  -d grant_type=password -d client_id=cotejo-dev \
  -d username=tenant-admin-a -d password=DEV-ONLY-not-a-secret \
  | sed -E 's/.*"access_token":"([^"]+)".*/\1/')
```

**2. Create a credential.** `201`; the secret is in this response only, so capture it now:

```bash
CREATED=$(curl -sk -X POST "$API/api/v1/api-credentials" \
  -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{"label":"billing integration"}')
CLIENT_ID=$(printf '%s' "$CREATED" | sed -E 's/.*"clientId":"([^"]+)".*/\1/')
CLIENT_SECRET=$(printf '%s' "$CREATED" | sed -E 's/.*"clientSecret":"([^"]+)".*/\1/')
unset CREATED
```

The body has the shape `{"clientId":"cotejo-int-...","clientSecret":"...","createdAt":"..."}`.

**3. Request a token with it (client credentials).** `200` with an `access_token` that lives 300 s and has no
refresh token:

```bash
MACHINE_TOKEN=$(curl -sk -X POST "$KC/realms/cotejo/protocol/openid-connect/token" \
  -d grant_type=client_credentials -d "client_id=$CLIENT_ID" --data-urlencode "client_secret=$CLIENT_SECRET" \
  | sed -E 's/.*"access_token":"([^"]+)".*/\1/')
```

The token carries `tenant_id` (the creator's tenant, fixed at creation), `principal_type=service` and the audience
`cotejo-api`.

**4. Call an endpoint with it.**

```bash
curl -sk -i -H "Authorization: Bearer $MACHINE_TOKEN" "$API/api/v1/api-credentials"
```

Today the answer is `403` with `code` `auth.principal_invalid`, for two reasons verified on 2026-12-14. (a) The machine
token has no `roles` claim (the realm emits `integration` only as a Hardcoded Role, not into the flat `roles` array that
the Api reads; issue #127). (b) Even with the role, the credential endpoints refuse machine tokens by design
(`auth.forbidden`) and no `integration` endpoint exists yet. So the example proves that the credential works at the
token endpoint; there is nothing for it to call yet. Do not build on machine tokens until #127 is closed (see
[Local authentication](authentication.md) section 3).

**5. List** (`200`, no secret; `createdAt` is `null` when unknown):

```bash
curl -sk -H "Authorization: Bearer $TOKEN" "$API/api/v1/api-credentials"
```

**6. Rotate.** `200` with the new secret. The old secret fails at once (`401` at the token endpoint), so update the
integration first or accept a short outage for it:

```bash
ROTATED=$(curl -sk -X POST "$API/api/v1/api-credentials/$CLIENT_ID/rotate" -H "Authorization: Bearer $TOKEN")
CLIENT_SECRET=$(printf '%s' "$ROTATED" | sed -E 's/.*"clientSecret":"([^"]+)".*/\1/'); unset ROTATED
```

Keycloak 26.8 answers the old secret with `401` (`invalid_client` or `unauthorized_client`).

**7. Revoke.** `204`; the client is deleted. New tokens cannot be obtained (`401` at the token endpoint); a second
revoke is `404`:

```bash
curl -sk -o /dev/null -w '%{http_code}\n' -X DELETE -H "Authorization: Bearer $TOKEN" "$API/api/v1/api-credentials/$CLIENT_ID"
```

The `tenant-admin` token lasts 300 s as well. If a step answers `401`, get a new one (step 1).

## 3. Rules for secrets

- **Shown once.** The secret is in the create or rotate response and nowhere else. No endpoint reads it again; if it is
  lost, rotate.
- **Never stored by Cotejo.** Cotejo keeps no copy and no tenant-to-credential table: the identity provider (Keycloak)
  holds the client and its secret, and the Api reads the credentials list from it. The tenant stores its own copy in its
  secret manager, never in source control, an issue, chat or a shared document.
- **Never logged.** Cotejo does not log, trace or tag secrets, tokens or bodies ([ADR-0010](adr/0010-logging-and-telemetry-conventions.md);
  the secret type masks its `ToString()`). The audit events of each operation carry the operation, client id and actor,
  never the secret or the label (ADR-0013 section 7). Do the same in client code: no `echo`, `set -x`, request or
  response body logging, or CI output.
- **A secret leaked or suspected: revoke it, then create a new one.**
  1. `DELETE /api/v1/api-credentials/{clientId}` (stops new tokens at once).
  2. `POST /api/v1/api-credentials` for a new credential, and give it to the integration through the secret manager.
  3. Tokens already issued stay valid up to about 330 s (section 5); rotation alone does not shorten that.

  Rotate in place only for planned changes or if the client id itself is not a concern. For a leak, revoke first,
  because it also removes the client id. If a Cotejo-side secret (anything outside the committed `DEV-ONLY` values)
  is exposed, treat it as compromised, rotate it and tell Security.

## 4. `cotejo-provisioner`

The Keycloak confidential client the Api uses to create, list, rotate and delete tenant machine clients through the
Keycloak Admin REST API (ADR-0011 section 5, ADR-0013 section 4). Tenants never use it, and its tokens are not for the Api.

| Question | Answer |
|---|---|
| What is it? | Client `cotejo-provisioner` of realm `cotejo`: confidential, client credentials only (service account on; standard, implicit and direct-grant flows off). In `src/Cotejo.AppHost/Keycloak/cotejo-realm.json` |
| Least privilege | Its service account has exactly two roles of the built-in `realm-management` client: `view-clients` and `manage-clients`. No user management, no realm admin. The separate `cotejo-onboarding` client holds users only (ADR-0014), so credentials never need `manage-users` |
| Where does its secret come from? | The AppHost secret parameter `cotejo-provisioner-secret` (user-secrets `Parameters:cotejo-provisioner-secret`, or env `Parameters__cotejo-provisioner-secret` for a headless run). The AppHost passes it to Keycloak as `COTEJO_PROVISIONER_SECRET`, which the realm import reads through `${COTEJO_PROVISIONER_SECRET}`, and to the Api as `Identity__ProvisionerClientSecret`. It is never committed; setup is in [Local authentication](authentication.md) section 1. The Identity options validator rejects an empty value, so credential calls fail without it |
| How does the Api use it? | `Cotejo.Identity` gets its token by client credentials, caches it until shortly before `exp`, and calls `admin/realms/cotejo/clients` (`Identity__BaseAddress`, `Identity__Realm`, default `cotejo`). Unsafe methods are never retried |

**The limit: tenant scoping is enforced in Cotejo code, not by Keycloak.** `manage-clients` is realm-wide: a holder of
the provisioner secret (or a bug in the Api) can change any client, including `cotejo-api`, the person-facing clients and
the provisioner itself. Keycloak has no notion of "this tenant's clients". What keeps a tenant to its own credentials is
the ownership rule in `KeycloakTenantClientManager.IsOwnedBy` (`src/Cotejo.Identity/Tenancy`, ADR-0011 A7), run before
every rotate and revoke and for the list. A client belongs to the caller only if:

- its id starts with `cotejo-int-`;
- its attribute `cotejo.managed` is `true`;
- its hardcoded `tenant_id` mapper equals the `tenant_id` of the caller's token (the only source of the tenant).

Anything else, including other tenants' clients and platform clients, answers `404 api_credentials.not_found`, never
`403`, so its existence is not revealed. Consequences: protect the provisioner secret like a realm-level secret, rotate
it on suspicion (change the user-secret and restart the AppHost in Development), and treat changes to the ownership
rule and to the mappers set at creation as security-sensitive. The tests that rotate or revoke another tenant's client (`ApiCredentialRotateRevokeTests`) are the
checks to keep green.

## 5. Revoke, rotate and the token window

Revoke deletes the client at the identity provider. An id that does not exist, belongs to another tenant, is not a
managed credential, is malformed, or was already revoked gives `404 api_credentials.not_found`, so a repeated revoke is
idempotent in effect. Rotation is immediate, with no overlap window.

### Window: about 330 s

Cotejo validates access tokens locally (signature, issuer, audience, `exp`); it never asks the identity provider whether
the client still exists. An access token issued before a revoke or a rotation therefore stays valid until it expires:

- machine token lifetime: 300 s, set on each client at creation (`KeycloakTenantClientManager.AccessTokenLifespanSeconds`);
- clock skew accepted by the Api: 30 s;
- maximum window: **300 s + 30 s = about 330 s**. New tokens cannot be obtained from the moment the client is deleted
  or the secret changes.

A faster cut-off needs a deny-list of client ids; it is not built (ADR-0011 A5). More in
[Local authentication](authentication.md) section 7.

## 6. Limit per tenant

- At most **10** credentials per tenant. The 11th `POST` gets `409 api_credentials.limit_reached` (verified live:
  10 creates succeed, the next ones return 409). Revoke one to free a slot.
- The value is the setting `ApiCredentials:MaxPerTenant` (default 10, valid range 1-100; an invalid value stops the Api
  at startup). The AppHost does not set it; override it as an Api configuration value, for example the environment
  variable `ApiCredentials__MaxPerTenant`.
- The limit is soft under concurrency: two creates at the same moment can exceed it by one (ADR-0013 section 5). Every
  credential counts, whether or not it is in use.

## 7. Audit and what is out of scope

Every create, rotate and revoke writes a `requested` and a `completed` Tenancy integration event through the outbox,
which the Audit module consumes into audit entries. Tenants have no endpoint to read them; only Cotejo operators do
(ADR-0013 section 7). Scheduled rotation, overlap windows, notifications, a seed machine client (#127), a production
runbook and customer-facing guides are out of scope for now.
