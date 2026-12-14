# API credentials

Self-service machine credentials of a tenant ([ADR-0013](adr/0013-self-service-api-credentials.md), token contract in
[ADR-0011](adr/0011-keycloak-tenant-model-and-token-contract.md)). Draft: review before using it outside the team.

All four endpoints need a `user` principal with the `tenant-admin` role. A machine token, `viewer` and `analyst` get
403 `auth.forbidden`; no token gets 401. The tenant comes only from the token; a query string is refused with 400.

| Endpoint | Success | Notes |
|---|---|---|
| `POST /api/v1/api-credentials` | 201 | Returns `clientId` and `clientSecret` once |
| `GET /api/v1/api-credentials` | 200 | Never returns a secret |
| `POST /api/v1/api-credentials/{clientId}/rotate` | 200 | Returns the new `clientSecret` once |
| `DELETE /api/v1/api-credentials/{clientId}` | 204 | Deletes the credential |

Responses that carry a secret send `Cache-Control: no-store` and `Pragma: no-cache`. Cotejo never stores a secret.

## Rotate

Rotation is immediate, with no overlap window: the old secret gets `invalid_client` (Keycloak 26.8 answers 401 with
`invalid_client` or `unauthorized_client`) as soon as the response is sent. Update the integration before rotating, or
expect a short outage for that integration.

## Revoke

Revoke deletes the client at the identity provider. An id that does not exist, belongs to another tenant, is not a
managed credential, or was already revoked gives 404 `api_credentials.not_found`, so a repeated revoke is idempotent in
effect.

### Revocation window: about 330 s

Cotejo validates access tokens locally (signature, issuer, audience, `exp`); it never asks the identity provider
whether the client still exists. An access token issued before the revoke (or before a rotation) therefore stays valid
until it expires:

- token lifetime: 300 s (5 min);
- clock skew accepted by the Api: 30 s;
- maximum window after a revoke: **300 s + 30 s = about 330 s**. New tokens cannot be obtained from the moment the
  client is deleted.

Scheduled rotation, overlap windows and notifications are out of scope for now.
