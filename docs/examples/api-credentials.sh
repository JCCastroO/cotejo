#!/usr/bin/env bash
# End-to-end walk through the self-service API credential lifecycle (docs/api-credentials.md section 2).
# Development only: it uses the seed user tenant-admin-a and its public DEV-ONLY password.
#
# Usage:
#   KC=https://localhost:<keycloak port> API=https://localhost:<api port> bash docs/examples/api-credentials.sh
# Both URLs are the https endpoints of the `keycloak` and `api` resources on the Aspire dashboard.
#
# The script never prints a token or a secret. It needs only bash and curl. Do not run it with `set -x`.
set -euo pipefail

: "${KC:?set KC to the https endpoint of the keycloak resource}"
: "${API:?set API to the https endpoint of the api resource}"
CURL=(curl -sk)   # -k: the ASP.NET Core development certificate; remove it if your tooling trusts that certificate

# Extracts a top-level JSON string member ($1) from stdin, without jq.
json_string() { sed -nE "s/.*\"$1\":\"([^\"]*)\".*/\1/p"; }

status() { printf '%-58s -> HTTP %s\n' "$1" "$2"; }

# 1. A person's token: tenant-admin of seed tenant A.
ADMIN_TOKEN=$("${CURL[@]}" -X POST "$KC/realms/cotejo/protocol/openid-connect/token" \
  -d grant_type=password -d client_id=cotejo-dev \
  -d username=tenant-admin-a --data-urlencode "password=DEV-ONLY-not-a-secret" | json_string access_token)
[ -n "$ADMIN_TOKEN" ] || { echo "No token: is KC the dashboard endpoint of keycloak?" >&2; exit 1; }

# 2. Create a credential. The secret is in this response only.
CREATED=$("${CURL[@]}" -X POST "$API/api/v1/api-credentials" \
  -H "Authorization: Bearer $ADMIN_TOKEN" -H "Content-Type: application/json" -d '{"label":"e2e example"}')
CLIENT_ID=$(printf '%s' "$CREATED" | json_string clientId)
CLIENT_SECRET=$(printf '%s' "$CREATED" | json_string clientSecret)
[ -n "$CLIENT_ID" ] && [ -n "$CLIENT_SECRET" ] || { echo "Create failed (limit reached? see section 6)" >&2; exit 1; }
echo "Created $CLIENT_ID (secret kept in a variable, not printed)"

# 3. Client-credentials request with the new credential.
machine_token_status() {   # prints the HTTP status of the token request, leaves the body in $MACHINE_BODY
  MACHINE_BODY=$("${CURL[@]}" -w '\n%{http_code}' -X POST "$KC/realms/cotejo/protocol/openid-connect/token" \
    -d grant_type=client_credentials -d "client_id=$CLIENT_ID" --data-urlencode "client_secret=$1")
  MACHINE_STATUS=${MACHINE_BODY##*$'\n'}
  MACHINE_BODY=${MACHINE_BODY%$'\n'*}
}
machine_token_status "$CLIENT_SECRET"
status "client credentials with the new secret" "$MACHINE_STATUS"
MACHINE_TOKEN=$(printf '%s' "$MACHINE_BODY" | json_string access_token)

# 4. Call an endpoint with the machine token. Today no endpoint accepts a service token (section 2, step 4 of the guide).
status "GET /api/v1/api-credentials with the machine token" \
  "$("${CURL[@]}" -o /dev/null -w '%{http_code}' -H "Authorization: Bearer $MACHINE_TOKEN" "$API/api/v1/api-credentials")"

# 5. List: the credential is there, without a secret.
status "GET /api/v1/api-credentials as tenant-admin" \
  "$("${CURL[@]}" -o /dev/null -w '%{http_code}' -H "Authorization: Bearer $ADMIN_TOKEN" "$API/api/v1/api-credentials")"

# 6. Rotate: the old secret stops working at once.
OLD_SECRET=$CLIENT_SECRET
ROTATED=$("${CURL[@]}" -X POST "$API/api/v1/api-credentials/$CLIENT_ID/rotate" -H "Authorization: Bearer $ADMIN_TOKEN")
CLIENT_SECRET=$(printf '%s' "$ROTATED" | json_string clientSecret)
[ -n "$CLIENT_SECRET" ] || { echo "Rotate failed" >&2; exit 1; }
machine_token_status "$OLD_SECRET"
status "client credentials with the OLD secret after rotate" "$MACHINE_STATUS"
machine_token_status "$CLIENT_SECRET"
status "client credentials with the NEW secret" "$MACHINE_STATUS"

# 7. Revoke: the client is deleted, no new token can be issued.
status "DELETE /api/v1/api-credentials/$CLIENT_ID" \
  "$("${CURL[@]}" -o /dev/null -w '%{http_code}' -X DELETE -H "Authorization: Bearer $ADMIN_TOKEN" "$API/api/v1/api-credentials/$CLIENT_ID")"
machine_token_status "$CLIENT_SECRET"
status "client credentials after revoke" "$MACHINE_STATUS"
status "DELETE again (idempotent in effect)" \
  "$("${CURL[@]}" -o /dev/null -w '%{http_code}' -X DELETE -H "Authorization: Bearer $ADMIN_TOKEN" "$API/api/v1/api-credentials/$CLIENT_ID")"
echo "Done. A token issued before the revoke stays valid up to about 330 s."
