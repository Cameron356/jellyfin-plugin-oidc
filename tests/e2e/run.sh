#!/usr/bin/env bash
#
# End-to-end test for the OIDC plugin.
#
# Starts a throwaway Jellyfin 12.2 and a throwaway mock OIDC provider on a
# private Docker network. Jellyfin is published on 127.0.0.1 only. Nothing
# here touches an existing Jellyfin or provider.
#
# Usage:
#   PUBLISH_DIR=/path/to/publish ./tests/e2e/run.sh
#
# Environment:
#   PUBLISH_DIR   directory containing the built plugin DLLs (required)
#   WORKDIR       scratch directory (default /tmp/jellyfin-oidc-e2e)
#   JF_PORT       host port for the throwaway Jellyfin (default 18196)
#   FT_ZIP        optional Release-12.x zip of the File Transformation plugin
#                 to install into the throwaway server (tests the injection);
#                 from github.com/IAmParadox27/jellyfin-plugin-file-transformation/releases
#   KEEP=1        keep containers and scratch directory for debugging
#
set -uo pipefail

HERE=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
PUBLISH_DIR=${PUBLISH_DIR:-}
WORKDIR=${WORKDIR:-/tmp/jellyfin-oidc-e2e}
JF_PORT=${JF_PORT:-18196}
MOCK_IP=${MOCK_IP:-10.243.0.10}
SUBNET=${SUBNET:-10.243.0.0/24}
KEEP=${KEEP:-0}
FT_ZIP=${FT_ZIP:-}

NET=jfsso-e2e
JF_CONTAINER=jfsso-e2e-jellyfin
MOCK_CONTAINER=jfsso-e2e-mock
JF="http://127.0.0.1:$JF_PORT"
ISSUER_BASE="http://$MOCK_IP:8080"
CLIENT_ID=jellyfin-oidc-e2e
ADMIN_USER=admin
ADMIN_PASS=e2e-admin-pass

PASS=0
FAIL=0
RESULTS=()

if [ -z "$PUBLISH_DIR" ] || [ ! -f "$PUBLISH_DIR/Jellyfin.Plugin.Oidc.dll" ]; then
  echo "PUBLISH_DIR must point at a directory containing Jellyfin.Plugin.Oidc.dll" >&2
  exit 2
fi

cleanup() {
  if [ "$KEEP" = "1" ]; then
    echo "KEEP=1: leaving containers and $WORKDIR in place"
    return
  fi
  docker rm -f "$JF_CONTAINER" "$MOCK_CONTAINER" >/dev/null 2>&1
  docker network rm "$NET" >/dev/null 2>&1
  remove_workdir
}
trap cleanup EXIT

remove_workdir() {
  rm -rf "$WORKDIR" 2>/dev/null && return
  sudo -n rm -rf "$WORKDIR" 2>/dev/null && return
  docker run --rm -v "$WORKDIR:/w" --entrypoint sh jellyfin/jellyfin:12.2 \
    -c 'rm -rf /w/* /w/.[!.]*' >/dev/null 2>&1 || true
}

record() { # name result detail
  local name=$1 result=$2 detail=${3:-}
  if [ "$result" = "ok" ]; then
    PASS=$((PASS + 1))
    RESULTS+=("PASS|$name|$detail")
    printf '[PASS] %s %s\n' "$name" "$detail"
  else
    FAIL=$((FAIL + 1))
    RESULTS+=("FAIL|$name|$detail")
    printf '[FAIL] %s %s\n' "$name" "$detail"
  fi
}

expect_eq() { # name expected actual
  if [ "$2" = "$3" ]; then record "$1" ok; else record "$1" fail "expected '$2', got '$3'"; fi
}

expect_contains() { # name haystack needle
  case "$2" in
    *"$3"*) record "$1" ok ;;
    *) record "$1" fail "missing '$3'" ;;
  esac
}

expect_not_contains() { # name haystack needle
  case "$2" in
    *"$3"*) record "$1" fail "unexpected '$3'" ;;
    *) record "$1" ok ;;
  esac
}

# ---------------------------------------------------------------- mock config
#
# Every issuer returns fixed claims. The "rename" issuer selects its claims by
# client_id, which lets one issuer serve several distinct subjects (that is
# what a rename attack looks like: same provider, different stable subject).

MOCK_CONFIG='{
  "interactiveLogin": false,
  "tokenCallbacks": [
    {"issuerId": "alice", "requestMappings": [{"requestParam": "code", "match": "*", "claims": {"sub": "alice-sub", "aud": ["jellyfin-oidc-e2e"], "preferred_username": "alice", "email_verified": true, "groups": ["media-users"]}}]},
    {"issuerId": "alice-upper", "requestMappings": [{"requestParam": "code", "match": "*", "claims": {"sub": "alice-sub", "aud": ["jellyfin-oidc-e2e"], "preferred_username": "ALICE", "email_verified": true, "groups": ["media-users"]}}]},
    {"issuerId": "bob", "requestMappings": [{"requestParam": "code", "match": "*", "claims": {"sub": "bob-sub", "aud": ["jellyfin-oidc-e2e"], "preferred_username": "bob", "email_verified": true, "groups": ["outsiders"]}}]},
    {"issuerId": "ghost", "requestMappings": [{"requestParam": "code", "match": "*", "claims": {"sub": "ghost-sub", "aud": ["jellyfin-oidc-e2e"], "preferred_username": "ghost", "email_verified": true, "groups": ["media-users"]}}]},
    {"issuerId": "dave", "requestMappings": [{"requestParam": "code", "match": "*", "claims": {"sub": "dave-sub", "aud": ["jellyfin-oidc-e2e"], "preferred_username": "dave", "email_verified": true, "groups": ["media-users"]}}]},
    {"issuerId": "erin", "requestMappings": [{"requestParam": "code", "match": "*", "claims": {"sub": "erin-sub", "aud": ["jellyfin-oidc-e2e"], "preferred_username": "erin", "email_verified": false, "groups": ["media-users"]}}]},
    {"issuerId": "carol", "requestMappings": [{"requestParam": "code", "match": "*", "claims": {"sub": "carol-sub", "aud": ["jellyfin-oidc-e2e"], "preferred_username": "carol", "email_verified": true, "groups": ["media-users", "admins"]}}]},
    {"issuerId": "newbie", "requestMappings": [{"requestParam": "code", "match": "*", "claims": {"sub": "newbie-sub", "aud": ["jellyfin-oidc-e2e"], "preferred_username": "newbie", "email_verified": true, "groups": ["media-users"]}}]},
    {"issuerId": "newboss", "requestMappings": [{"requestParam": "code", "match": "*", "claims": {"sub": "newboss-sub", "aud": ["jellyfin-oidc-e2e"], "preferred_username": "newboss", "email_verified": true, "groups": ["media-users", "admins"]}}]},
    {"issuerId": "no-email", "requestMappings": [{"requestParam": "code", "match": "*", "claims": {"sub": "no-email-sub", "aud": ["jellyfin-oidc-e2e"], "preferred_username": "alice", "groups": ["media-users"]}}]},
    {"issuerId": "rename", "requestMappings": [
      {"requestParam": "client_id", "match": "rename-victim", "claims": {"sub": "victim-sub", "aud": ["rename-victim"], "preferred_username": "alice", "email_verified": true, "groups": ["media-users"]}},
      {"requestParam": "client_id", "match": "rename-self", "claims": {"sub": "victim-sub", "aud": ["rename-self"], "preferred_username": "bob", "email_verified": true, "groups": ["media-users"]}},
      {"requestParam": "client_id", "match": "rename-thief", "claims": {"sub": "thief-sub", "aud": ["rename-thief"], "preferred_username": "alice", "email_verified": true, "groups": ["media-users"]}},
      {"requestParam": "client_id", "match": "rename-boss", "claims": {"sub": "boss-sub", "aud": ["rename-boss"], "preferred_username": "boss", "email_verified": true, "groups": ["media-users"]}},
      {"requestParam": "client_id", "match": "rename-frank", "claims": {"sub": "frank-sub", "aud": ["rename-frank"], "preferred_username": "frank", "email_verified": true, "groups": ["media-users"]}},
      {"requestParam": "code", "match": "*", "claims": {"sub": "fallback-sub", "aud": ["jellyfin-oidc-e2e"], "preferred_username": "nobody", "email_verified": true, "groups": ["media-users"]}}
    ]},
    {"issuerId": "missing-name", "requestMappings": [{"requestParam": "code", "match": "*", "claims": {"sub": "nameless-sub", "aud": ["jellyfin-oidc-e2e"], "email_verified": true, "groups": ["media-users"]}}]},
    {"issuerId": "approval", "requestMappings": [
      {"requestParam": "client_id", "match": "approval-gina", "claims": {"sub": "gina-sub", "aud": ["approval-gina"], "preferred_username": "gina", "email": "gina@example.com", "email_verified": true, "groups": ["media-users"]}},
      {"requestParam": "client_id", "match": "approval-thief", "claims": {"sub": "thief-sub", "aud": ["approval-thief"], "preferred_username": "henry", "email": "thief@example.com", "email_verified": true, "groups": ["media-users"]}},
      {"requestParam": "client_id", "match": "approval-ivan", "claims": {"sub": "ivan-sub", "aud": ["approval-ivan"], "preferred_username": "ivan", "email": "ivan@example.com", "email_verified": true, "groups": ["media-users"]}},
      {"requestParam": "client_id", "match": "approval-other", "claims": {"sub": "other-sub", "aud": ["approval-other"], "preferred_username": "henry", "email": "other@example.com", "email_verified": true, "groups": ["media-users"]}},
      {"requestParam": "client_id", "match": "approval-boss", "claims": {"sub": "boss2-sub", "aud": ["approval-boss"], "preferred_username": "boss", "email": "boss2@example.com", "email_verified": true, "groups": ["media-users"]}},
      {"requestParam": "client_id", "match": "approval-owner", "claims": {"sub": "owner-sub", "aud": ["approval-owner"], "preferred_username": "owneracct", "email": "owner@example.com", "email_verified": true, "groups": ["media-users", "admins"]}}
    ]}
  ]
}'

# ---------------------------------------------------------------- start stack

docker rm -f "$JF_CONTAINER" "$MOCK_CONTAINER" >/dev/null 2>&1
docker network rm "$NET" >/dev/null 2>&1
remove_workdir
mkdir -p "$WORKDIR/jf/config/plugins/OIDC" "$WORKDIR/jf/cache" "$WORKDIR/http"
printf '%s' "$MOCK_CONFIG" > "$WORKDIR/mock-config.json"

cp "$PUBLISH_DIR/Jellyfin.Plugin.Oidc.dll" \
   "$PUBLISH_DIR/Duende.IdentityModel.dll" \
   "$PUBLISH_DIR/Duende.IdentityModel.OidcClient.dll" \
   "$PUBLISH_DIR/Microsoft.IdentityModel.Abstractions.dll" \
   "$PUBLISH_DIR/Microsoft.IdentityModel.JsonWebTokens.dll" \
   "$PUBLISH_DIR/Microsoft.IdentityModel.Logging.dll" \
   "$PUBLISH_DIR/Microsoft.IdentityModel.Tokens.dll" \
   "$PUBLISH_DIR/Microsoft.Bcl.Cryptography.dll" \
   "$WORKDIR/jf/config/plugins/OIDC/"

if [ -n "$FT_ZIP" ] && [ -f "$FT_ZIP" ]; then
  mkdir -p "$WORKDIR/jf/config/plugins/FileTransformation" \
    "$WORKDIR/jf/config/plugins/configurations"
  python3 -c 'import sys, zipfile; zipfile.ZipFile(sys.argv[1]).extractall(sys.argv[2])' \
    "$FT_ZIP" "$WORKDIR/jf/config/plugins/FileTransformation" || exit 3
  # A second registration for the same file, using the literal name, exactly as
  # Media Bar, Plugin Pages and Home Screen Sections register it on the live
  # server. File Transformation keys registrations by the pattern string and
  # runs only the exact-key list for a request; a regex registration for the
  # same file is ignored while that list exists. Without this competitor the
  # throwaway server cannot catch that mistake (the live bug).
  cat > "$WORKDIR/jf/config/plugins/configurations/Jellyfin.Plugin.FileTransformation.xml" <<'XML'
<?xml version="1.0" encoding="utf-8"?>
<PluginConfiguration xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xmlns:xsd="http://www.w3.org/2001/XMLSchema">
  <DebugLoggingState>Disabled</DebugLoggingState>
  <Transformations>
    <PluginDefinedTransformation>
      <Id>11111111-2222-3333-4444-555555555555</Id>
      <FilenamePattern>index.html</FilenamePattern>
      <SearchText>&lt;/body&gt;</SearchText>
      <ReplaceText>&lt;!-- ft-literal-index --&gt;&lt;/body&gt;</ReplaceText>
    </PluginDefinedTransformation>
  </Transformations>
</PluginConfiguration>
XML
  echo "File Transformation installed in the throwaway server (with a literal index.html competitor)"
else
  echo "FT_ZIP not set: File Transformation is absent (testing the graceful path)"
fi

docker network create --subnet "$SUBNET" "$NET" >/dev/null || exit 3

docker run -d --name "$MOCK_CONTAINER" --network "$NET" --ip "$MOCK_IP" \
  -e JSON_CONFIG="$(cat "$WORKDIR/mock-config.json")" \
  ghcr.io/navikt/mock-oauth2-server:6.1.1 >/dev/null || exit 3

start_jellyfin() {
  docker run -d --name "$JF_CONTAINER" --network "$NET" \
    -p "127.0.0.1:$JF_PORT:8096" \
    -v "$WORKDIR/jf/config:/config" \
    -v "$WORKDIR/jf/cache:/cache" \
    jellyfin/jellyfin:12.2 >/dev/null
}

start_jellyfin || exit 3

echo "Waiting for the mock provider…"
for _ in $(seq 1 60); do
  curl -sf "$ISSUER_BASE/alice/.well-known/openid-configuration" >/dev/null && break
  sleep 1
done
curl -sf "$ISSUER_BASE/alice/.well-known/openid-configuration" >/dev/null || {
  echo "mock provider did not start" >&2
  docker logs "$MOCK_CONTAINER" >&2
  exit 3
}

echo "Waiting for Jellyfin…"
# Docker occasionally leaves the host-side port mapping dead after a previous
# container was removed; the app is fine inside the container but the host URL
# never answers. One clean recreate is enough when that happens.
READY=0
for attempt in 1 2; do
  for _ in $(seq 1 120); do
    if curl -sf "$JF/System/Info/Public" >/dev/null; then
      READY=1
      break
    fi
    STATUS=$(docker inspect -f '{{.State.Status}}' "$JF_CONTAINER" 2>/dev/null || echo missing)
    if [ "$STATUS" != "running" ]; then
      echo "Jellyfin container is '$STATUS'" >&2
      break
    fi
    sleep 1
  done
  [ "$READY" = "1" ] && break
  if [ "$attempt" = "1" ]; then
    echo "Jellyfin did not answer; recreating the container once" >&2
    docker rm -f "$JF_CONTAINER" >/dev/null 2>&1
    start_jellyfin || exit 3
  fi
done
if [ "$READY" != "1" ]; then
  echo "Jellyfin did not start" >&2
  docker logs --tail 60 "$JF_CONTAINER" >&2
  exit 3
fi

# ------------------------------------------------------------ initial setup

# Jellyfin 12.2 seeds a "root" user; waiting for /System/Info/Public is not
# enough because the user manager initialises later. Poll FirstUser, then do
# the wizard, and check every response.
for _ in $(seq 1 120); do
  curl -sf "$JF/Startup/FirstUser" >/dev/null && break
  sleep 1
done
if ! curl -sf "$JF/Startup/FirstUser" >/dev/null; then
  echo "Jellyfin user manager never became ready" >&2
  docker logs --tail 40 "$JF_CONTAINER" >&2
  exit 3
fi

SETUP_CODE=$(curl -s -o /dev/null -w '%{http_code}' -X POST "$JF/Startup/User" \
  -H 'Content-Type: application/json' \
  -d "{\"Name\":\"$ADMIN_USER\",\"Password\":\"$ADMIN_PASS\"}")
if [ "$SETUP_CODE" != "204" ]; then
  echo "POST /Startup/User failed with $SETUP_CODE" >&2
  exit 3
fi

SETUP_CODE=$(curl -s -o /dev/null -w '%{http_code}' -X POST "$JF/Startup/Complete")
if [ "$SETUP_CODE" != "204" ]; then
  echo "POST /Startup/Complete failed with $SETUP_CODE" >&2
  exit 3
fi

AUTH=$(curl -s -X POST "$JF/Users/AuthenticateByName" \
  -H 'Content-Type: application/json' \
  -H 'Authorization: MediaBrowser Client="e2e", Device="e2e", DeviceId="e2e-admin", Version="1.0"' \
  -d "{\"Username\":\"$ADMIN_USER\",\"Pw\":\"$ADMIN_PASS\"}")
ADMIN_TOKEN=$(printf '%s' "$AUTH" | jq -r '.AccessToken // empty')
if [ -z "$ADMIN_TOKEN" ]; then
  echo "could not authenticate the test admin: $AUTH" >&2
  exit 3
fi

ADMIN_AUTH=(-H "Authorization: MediaBrowser Token=\"$ADMIN_TOKEN\"" -H 'Content-Type: application/json')

mkuser() {
  curl -s -X POST "$JF/Users/New" "${ADMIN_AUTH[@]}" -d "{\"Name\":\"$1\"}" | jq -r '.Id // empty'
}

ALICE_ID=$(mkuser alice)
BOB_ID=$(mkuser bob)
CAROL_ID=$(mkuser carol)
DAVE_ID=$(mkuser dave)
ERIN_ID=$(mkuser erin)
FRANK_ID=$(mkuser frank)
BOSS_ID=$(mkuser boss)
GINA_ID=$(mkuser gina)
HENRY_ID=$(mkuser henry)
IVAN_ID=$(mkuser ivan)
OWNER_ID=$(mkuser owneracct)

if [ -z "$ALICE_ID" ] || [ -z "$DAVE_ID" ] || [ -z "$BOSS_ID" ]; then
  echo "could not create test users" >&2
  exit 3
fi

set_admin() { # userId true|false
  local policy
  policy=$(curl -s "$JF/Users/$1" "${ADMIN_AUTH[@]}" | jq --argjson admin "$2" '.Policy | .IsAdministrator = $admin')
  curl -s -X POST "$JF/Users/$1/Policy" "${ADMIN_AUTH[@]}" -d "$policy" >/dev/null
}

# Disable dave, make boss and owneracct administrators.
DAVE_POLICY=$(curl -s "$JF/Users/$DAVE_ID" "${ADMIN_AUTH[@]}" | jq '.Policy | .IsDisabled = true')
curl -s -X POST "$JF/Users/$DAVE_ID/Policy" "${ADMIN_AUTH[@]}" -d "$DAVE_POLICY" >/dev/null
set_admin "$BOSS_ID" true
set_admin "$OWNER_ID" true

is_admin() { # userId
  curl -s "$JF/Users/$1" "${ADMIN_AUTH[@]}" | jq -r '.Policy.IsAdministrator'
}

configure() { # issuer allowedGroupsJson adminGroupsJson allowCreate [clientId] [requireVerified] [insecureCookies] [mode]
  local issuer=$1 allowed=$2 admins=$3 create=$4
  local clientId=${5:-$CLIENT_ID}
  local verified=${6:-true}
  local insecure=${7:-true}
  local mode=${8:-trust-username}
  local confirm=false
  [ "$mode" = "trust-username" ] && confirm=true
  local body
  body=$(jq -n \
    --arg issuer "$issuer" \
    --arg clientId "$clientId" \
    --argjson allowed "$allowed" \
    --argjson admins "$admins" \
    --argjson create "$create" \
    --argjson verified "$verified" \
    --argjson insecure "$insecure" \
    --arg mode "$mode" \
    --argjson confirm "$confirm" \
    --arg base "$JF" \
    '{issuer: $issuer, clientId: $clientId, clientSecret: "", scopes: "openid profile email groups",
      usernameClaim: "preferred_username", groupsClaim: "groups", allowedGroups: $allowed,
      adminGroups: $admins, buttonText: "Sign in with the test provider",
      firstSignInMode: $mode, confirmUnsafeFirstSignIn: $confirm, allowCreatingNewUsers: $create,
      requireVerifiedEmail: $verified, allowInsecureCookies: $insecure, publicBaseUrl: $base}')
  curl -s -X POST "$JF/sso/admin/config" "${ADMIN_AUTH[@]}" -d "$body" | jq -e '.saved == true' >/dev/null
}

sign_in() { # issuerId prefix
  local issuer=$1 prefix=$2
  curl -s -c "$prefix.jar" -b "$prefix.jar" -L -o "$prefix.callback.html" \
    "$JF/sso/start?returnUrl=%2Fsso%2Flink"
  local handle
  handle=$(sed -n 's/.*const handle = "\([^"]*\)".*/\1/p' "$prefix.callback.html" | head -1)
  curl -s -b "$prefix.jar" -c "$prefix.jar" -o "$prefix.complete.json" -w '%{http_code}' \
    -X POST "$JF/sso/complete" -H 'Content-Type: application/json' \
    -d "{\"handle\":\"$handle\",\"deviceId\":\"e2e-$issuer\",\"deviceName\":\"E2E Browser\",\"appName\":\"Jellyfin Web\",\"appVersion\":\"e2e\"}" \
    > "$prefix.code"
}

me_name() { # token
  curl -s "$JF/Users/Me" -H "Authorization: MediaBrowser Token=\"$1\"" | jq -r '.Name // empty'
}

login_name() { # prefix -> username the issued token belongs to
  me_name "$(jq -r '.accessToken // empty' "$1.complete.json")"
}

links_json() { curl -s "$JF/sso/admin/links" "${ADMIN_AUTH[@]}"; }

pending_json() { curl -s "$JF/sso/admin/pending" "${ADMIN_AUTH[@]}"; }

approve_pending() { # id [userId]
  local id=$1 userId=${2:-}
  local body
  if [ -n "$userId" ]; then
    body=$(jq -n --arg id "$id" --arg userId "$userId" '{id: $id, userId: $userId}')
  else
    body=$(jq -n --arg id "$id" '{id: $id, createUser: true}')
  fi
  curl -s -o "$WORKDIR/http/approve.json" -w '%{http_code}' \
    -X POST "$JF/sso/admin/pending/approve" "${ADMIN_AUTH[@]}" -d "$body"
}

reject_pending() { # id
  local body
  body=$(jq -n --arg id "$1" '{id: $id}')
  curl -s -o "$WORKDIR/http/reject.json" -w '%{http_code}' \
    -X POST "$JF/sso/admin/pending/reject" "${ADMIN_AUTH[@]}" -d "$body"
}

# ------------------------------------------------------------- plugin loaded

PLUGINS=$(curl -s "$JF/Plugins" "${ADMIN_AUTH[@]}")
expect_eq "plugin listed and active" "true" "$(printf '%s' "$PLUGINS" | jq -r '[.[] | select(.Name == "OIDC" and .Status == "Active")] | length > 0')"

CONFIG_PAGE=$(curl -s "$JF/web/configurationpage?name=OIDC")
expect_contains "config page served" "$CONFIG_PAGE" 'data-controller="__plugin/OIDC.js"'
CONFIG_JS=$(curl -s "$JF/web/configurationpage?name=OIDC.js")
expect_contains "config page module served" "$CONFIG_JS" "export default"

# ------------------------------------------------------- login page button

LOGIN_JS_HEADERS=$(curl -s -D - -o /dev/null "$JF/sso/login.js")
expect_eq "login script is served" "200" "$(printf '%s' "$LOGIN_JS_HEADERS" | head -1 | awk '{print $2}')"
expect_contains "login script is JavaScript" "$(printf '%s' "$LOGIN_JS_HEADERS" | tr -d '\r' | grep -i '^content-type:')" "javascript"
expect_contains "login script disables itself when the setting is off" "$(curl -s "$JF/sso/login.js")" '"enabled":false'
expect_eq "login button defaults to off" "false" \
  "$(curl -s "$JF/sso/admin/config" "${ADMIN_AUTH[@]}" | jq -r '.showLoginButton')"
expect_not_contains "index.html has no login script by default" \
  "$(curl -s "$JF/web/index.html")" "/sso/login.js"

# ---------------------------------------------------------- defaults/guardrails

# Saving without a first-sign-in mode keeps the default (admin approval).
DEFAULT_BODY=$(jq -n \
  --arg issuer "$ISSUER_BASE/alice" \
  --arg clientId "$CLIENT_ID" \
  --arg base "$JF" \
  '{issuer: $issuer, clientId: $clientId, clientSecret: "", scopes: "openid profile email groups",
    usernameClaim: "preferred_username", groupsClaim: "groups", allowedGroups: ["media-users"],
    adminGroups: ["admins"], buttonText: "Sign in", allowCreatingNewUsers: false,
    requireVerifiedEmail: true, allowInsecureCookies: true, publicBaseUrl: $base}')
curl -s -X POST "$JF/sso/admin/config" "${ADMIN_AUTH[@]}" -d "$DEFAULT_BODY" | jq -e '.saved == true' >/dev/null
expect_eq "first sign-in defaults to admin approval" "admin-approval" \
  "$(curl -s "$JF/sso/admin/config" "${ADMIN_AUTH[@]}" | jq -r '.firstSignInMode')"

# Enabling the login button makes /sso/login.js active and, when File
# Transformation is installed, adds its script tag to index.html. Without File
# Transformation the page must stay untouched and saving must warn.
ENABLE_BODY=$(printf '%s' "$DEFAULT_BODY" | jq '.showLoginButton = true')
ENABLE_RESULT=$(curl -s -X POST "$JF/sso/admin/config" "${ADMIN_AUTH[@]}" -d "$ENABLE_BODY")
expect_eq "enabling the login button saves" "true" "$(printf '%s' "$ENABLE_RESULT" | jq -r '.saved // false')"
BUTTON_CONFIG=$(curl -s "$JF/sso/admin/config" "${ADMIN_AUTH[@]}")
expect_eq "login button setting is stored" "true" "$(printf '%s' "$BUTTON_CONFIG" | jq -r '.showLoginButton')"
expect_contains "login script is enabled after saving" "$(curl -s "$JF/sso/login.js")" '"enabled":true'
expect_contains "login script uses the configured button text" "$(curl -s "$JF/sso/login.js")" "Sign in"

if [ -n "$FT_ZIP" ] && [ -f "$FT_ZIP" ]; then
  expect_eq "File Transformation is detected" "true" "$(printf '%s' "$BUTTON_CONFIG" | jq -r '.fileTransformationDetected')"
  expect_eq "the injection is registered" "true" "$(printf '%s' "$BUTTON_CONFIG" | jq -r '.loginButtonRegistered')"
  INDEX_WITH_BUTTON=$(curl -s "$JF/web/index.html")
  # The competitor registration above must have run: it proves the request took
  # File Transformation's exact-key path, which is the path that hid the live
  # button. Our tag has to survive next to it.
  expect_contains "a literal index.html transformation runs alongside ours" \
    "$INDEX_WITH_BUTTON" "ft-literal-index"
  expect_contains "index.html loads the login script" "$INDEX_WITH_BUTTON" "/sso/login.js"
  expect_eq "the login script tag is added once" "1" \
    "$(printf '%s' "$INDEX_WITH_BUTTON" | grep -o "/sso/login.js" | wc -l | tr -d ' ')"
  TAG_OFFSET=$(grep -bo "/sso/login.js" <<<"$INDEX_WITH_BUTTON" | head -1 | cut -d: -f1)
  BODY_OFFSET=$(grep -bo "</body>" <<<"$INDEX_WITH_BUTTON" | tail -1 | cut -d: -f1)
  if [ -n "$TAG_OFFSET" ] && [ -n "$BODY_OFFSET" ] && [ "$TAG_OFFSET" -lt "$BODY_OFFSET" ]; then
    record "the login script tag is before the body end" ok
  else
    record "the login script tag is before the body end" fail "tag=$TAG_OFFSET body=$BODY_OFFSET"
  fi
else
  expect_eq "File Transformation is reported absent" "false" "$(printf '%s' "$BUTTON_CONFIG" | jq -r '.fileTransformationDetected')"
  expect_eq "nothing is registered without File Transformation" "false" "$(printf '%s' "$BUTTON_CONFIG" | jq -r '.loginButtonRegistered')"
  expect_not_contains "index.html stays untouched without File Transformation" \
    "$(curl -s "$JF/web/index.html")" "/sso/login.js"
  expect_contains "saving warns that File Transformation is missing" \
    "$(printf '%s' "$ENABLE_RESULT" | jq -r '.warnings | join(" ")')" "File Transformation"
fi

# Turning the setting off removes the script again.
DISABLE_BODY=$(printf '%s' "$DEFAULT_BODY" | jq '.showLoginButton = false')
curl -s -X POST "$JF/sso/admin/config" "${ADMIN_AUTH[@]}" -d "$DISABLE_BODY" >/dev/null
expect_eq "login button setting is off again" "false" \
  "$(curl -s "$JF/sso/admin/config" "${ADMIN_AUTH[@]}" | jq -r '.showLoginButton')"
expect_not_contains "turning the login button off removes the tag" \
  "$(curl -s "$JF/web/index.html")" "/sso/login.js"

# Switching to trust-username is refused unless the administrator typed the
# acknowledgement (the page only sets the flag after "I understand" is typed).
TRUST_UNCONFIRMED=$(printf '%s' "$DEFAULT_BODY" | jq '.firstSignInMode = "trust-username"')
TRUST_CODE=$(curl -s -o "$WORKDIR/http/trust-unconfirmed.json" -w '%{http_code}' \
  -X POST "$JF/sso/admin/config" "${ADMIN_AUTH[@]}" -d "$TRUST_UNCONFIRMED")
expect_eq "saving trust-username without confirmation is refused" "400" "$TRUST_CODE"
expect_eq "the refusal has a distinct reason" "unsafe-mode-not-confirmed" \
  "$(jq -r '.reason // empty' "$WORKDIR/http/trust-unconfirmed.json")"
expect_contains "the refusal explains the typed confirmation" \
  "$(jq -r '.message // empty' "$WORKDIR/http/trust-unconfirmed.json")" "I understand"
expect_eq "the refused save did not change the mode" "admin-approval" \
  "$(curl -s "$JF/sso/admin/config" "${ADMIN_AUTH[@]}" | jq -r '.firstSignInMode')"

TRUST_CONFIRMED=$(printf '%s' "$TRUST_UNCONFIRMED" | jq '.confirmUnsafeFirstSignIn = true')
TRUST_SAVE=$(curl -s -X POST "$JF/sso/admin/config" "${ADMIN_AUTH[@]}" -d "$TRUST_CONFIRMED" | jq -r '.saved // false')
expect_eq "saving trust-username with confirmation works" "true" "$TRUST_SAVE"
expect_eq "the confirmed unsafe mode is stored" "trust-username" \
  "$(curl -s "$JF/sso/admin/config" "${ADMIN_AUTH[@]}" | jq -r '.firstSignInMode')"

# A later save that keeps the unsafe mode also needs the flag.
KEEP_TRUST_CODE=$(curl -s -o "$WORKDIR/http/trust-keep.json" -w '%{http_code}' \
  -X POST "$JF/sso/admin/config" "${ADMIN_AUTH[@]}" -d "$TRUST_UNCONFIRMED")
expect_eq "keeping trust-username without confirmation is refused" "400" "$KEEP_TRUST_CODE"

# Switching back needs no confirmation.
BACK_BODY=$(printf '%s' "$DEFAULT_BODY" | jq '.firstSignInMode = "admin-approval"')
BACK_SAVE=$(curl -s -X POST "$JF/sso/admin/config" "${ADMIN_AUTH[@]}" -d "$BACK_BODY" | jq -r '.saved // false')
expect_eq "admin approval saves without confirmation" "true" "$BACK_SAVE"

# The redirect URI must not be built from the request's Host header: sign-in
# refuses to start while the public base URL is empty.
NO_BASE_BODY=$(printf '%s' "$DEFAULT_BODY" | jq '.publicBaseUrl = ""')
curl -s -X POST "$JF/sso/admin/config" "${ADMIN_AUTH[@]}" -d "$NO_BASE_BODY" >/dev/null
NO_BASE_START=$(curl -s -o "$WORKDIR/http/no-base.html" -w '%{http_code}' "$JF/sso/start")
expect_eq "sign-in refuses to start without a public base URL" "503" "$NO_BASE_START"
expect_contains "the missing base URL message is for the owner" \
  "$(cat "$WORKDIR/http/no-base.html")" "public base URL"

# ------------------------------------------------------------ start redirect

configure "$ISSUER_BASE/alice" '["media-users"]' '["admins"]' false "$CLIENT_ID" true false
START_HEADERS=$(curl -s -D - -o /dev/null -c "$WORKDIR/http/start.jar" "$JF/sso/start?returnUrl=%2Fsso%2Flink")
LOCATION=$(printf '%s' "$START_HEADERS" | tr -d '\r' | sed -n 's/^[Ll]ocation: //p' | head -1)
expect_contains "authorize redirect has PKCE S256" "$LOCATION" "code_challenge_method=S256"
expect_contains "authorize redirect has state" "$LOCATION" "state="
expect_contains "authorize redirect has nonce" "$LOCATION" "nonce="
expect_not_contains "authorize redirect has no token" "$LOCATION" "AccessToken"

LOGIN_COOKIE=$(printf '%s' "$START_HEADERS" | tr -d '\r' | grep -i '^set-cookie: jellyfin_oidc_login=' | tr 'A-Z' 'a-z')
expect_contains "login cookie is set" "$LOGIN_COOKIE" "jellyfin_oidc_login="
expect_contains "login cookie is Secure by default" "$LOGIN_COOKIE" "secure"

configure "$ISSUER_BASE/alice" '["media-users"]' '["admins"]' false "$CLIENT_ID" true true
START_HTTP=$(curl -s -D - -o /dev/null -c "$WORKDIR/http/start.jar" "$JF/sso/start?returnUrl=%2Fsso%2Flink")
LOGIN_COOKIE=$(printf '%s' "$START_HTTP" | tr -d '\r' | grep -i '^set-cookie: jellyfin_oidc_login=' | tr 'A-Z' 'a-z')
expect_contains "login cookie is still set for the test server" "$LOGIN_COOKIE" "jellyfin_oidc_login="
expect_not_contains "insecure test setting drops the Secure flag" "$LOGIN_COOKIE" "secure"

# --------------------------------------------------------------- allowed login

configure "$ISSUER_BASE/alice" '["media-users"]' '["admins"]' false
sign_in alice "$WORKDIR/http/alice"
expect_eq "allowed login returns 200" "200" "$(cat "$WORKDIR/http/alice.code")"
ALICE_TOKEN=$(jq -r '.accessToken // empty' "$WORKDIR/http/alice.complete.json")
expect_eq "allowed login identifies alice" "alice" "$(me_name "$ALICE_TOKEN")"
expect_eq "allowed non-admin stays non-admin" "false" "$(is_admin "$ALICE_ID")"

configure "$ISSUER_BASE/alice-upper" '["media-users"]' '["admins"]' false
sign_in alice-upper "$WORKDIR/http/alice-upper"
expect_eq "username match is case-insensitive" "200" "$(cat "$WORKDIR/http/alice-upper.code")"
expect_eq "case-insensitive login names alice" "alice" "$(login_name "$WORKDIR/http/alice-upper")"

# --------------------------------------------------------------- refusals

configure "$ISSUER_BASE/bob" '["media-users"]' '["admins"]' false
sign_in bob "$WORKDIR/http/bob"
expect_eq "wrong group refused" "403" "$(cat "$WORKDIR/http/bob.code")"
expect_contains "wrong group message" "$(cat "$WORKDIR/http/bob.complete.json")" "not allowed here"

configure "$ISSUER_BASE/ghost" '["media-users"]' '["admins"]' false
sign_in ghost "$WORKDIR/http/ghost"
expect_eq "unknown user refused" "403" "$(cat "$WORKDIR/http/ghost.code")"
expect_contains "unknown user message" "$(cat "$WORKDIR/http/ghost.complete.json")" "no Jellyfin account"

configure "$ISSUER_BASE/dave" '["media-users"]' '["admins"]' false
sign_in dave "$WORKDIR/http/dave"
expect_eq "disabled user refused" "403" "$(cat "$WORKDIR/http/dave.code")"
expect_contains "disabled user message" "$(cat "$WORKDIR/http/dave.complete.json")" "disabled"

configure "$ISSUER_BASE/erin" '["media-users"]' '["admins"]' false
sign_in erin "$WORKDIR/http/erin"
expect_eq "unverified e-mail refused" "403" "$(cat "$WORKDIR/http/erin.code")"
expect_contains "unverified e-mail message" "$(cat "$WORKDIR/http/erin.complete.json")" "not verified"

configure "$ISSUER_BASE/missing-name" '["media-users"]' '["admins"]' false
sign_in missing-name "$WORKDIR/http/no-name"
expect_eq "missing username refused" "403" "$(cat "$WORKDIR/http/no-name.code")"
expect_contains "missing username message" "$(cat "$WORKDIR/http/no-name.complete.json")" "did not send a username"

# A provider that never sends email_verified: refused by default, allowed only
# when the administrator turns the requirement off.
configure "$ISSUER_BASE/no-email" '["media-users"]' '["admins"]' false
sign_in no-email "$WORKDIR/http/no-email"
expect_eq "missing email_verified refused by default" "403" "$(cat "$WORKDIR/http/no-email.code")"
expect_contains "missing email_verified message" "$(cat "$WORKDIR/http/no-email.complete.json")" "did not confirm your e-mail"

configure "$ISSUER_BASE/no-email" '["media-users"]' '["admins"]' false "$CLIENT_ID" false
sign_in no-email "$WORKDIR/http/no-email-ok"
expect_eq "missing email_verified allowed when the setting is off" "200" "$(cat "$WORKDIR/http/no-email-ok.code")"
expect_eq "missing email_verified login names alice" "alice" "$(login_name "$WORKDIR/http/no-email-ok")"

# ------------------------------------------------------------- admin grant

configure "$ISSUER_BASE/carol" '["media-users"]' '["admins"]' false
sign_in carol "$WORKDIR/http/carol"
expect_eq "admin group login returns 200" "200" "$(cat "$WORKDIR/http/carol.code")"
expect_eq "admin group grants administrator" "true" "$(is_admin "$CAROL_ID")"

# Alice (not in an admin group) is not promoted by her next sign-in.
configure "$ISSUER_BASE/alice" '["media-users"]' '["admins"]' false
sign_in alice "$WORKDIR/http/alice2"
expect_eq "non-admin login succeeds again" "200" "$(cat "$WORKDIR/http/alice2.code")"
expect_eq "non-admin is still not admin" "false" "$(is_admin "$ALICE_ID")"

# An existing admin is never demoted by a normal sign-in.
set_admin "$ALICE_ID" true
sign_in alice "$WORKDIR/http/alice3"
expect_eq "existing admin is not demoted" "true" "$(is_admin "$ALICE_ID")"
set_admin "$ALICE_ID" false

# --------------------------------------------------------- create user + empty

configure "$ISSUER_BASE/newbie" '["media-users"]' '["admins"]' true
sign_in newbie "$WORKDIR/http/newbie"
expect_eq "create-on login returns 200" "200" "$(cat "$WORKDIR/http/newbie.code")"
NEWBIE_ID=$(curl -s "$JF/Users" "${ADMIN_AUTH[@]}" | jq -r '.[] | select(.Name == "newbie") | .Id')
if [ -n "$NEWBIE_ID" ]; then record "unknown user was created" ok; else record "unknown user was created" fail; fi
expect_eq "created user can use the token" "newbie" "$(login_name "$WORKDIR/http/newbie")"

# A created user is never an administrator, even when their groups match.
configure "$ISSUER_BASE/newboss" '["media-users"]' '["admins"]' true
sign_in newboss "$WORKDIR/http/newboss"
expect_eq "created user login returns 200" "200" "$(cat "$WORKDIR/http/newboss.code")"
NEWBOSS_ID=$(curl -s "$JF/Users" "${ADMIN_AUTH[@]}" | jq -r '.[] | select(.Name == "newboss") | .Id')
expect_eq "created user is not an administrator" "false" "$(is_admin "$NEWBOSS_ID")"

configure "$ISSUER_BASE/alice" '[]' '["admins"]' false
sign_in alice "$WORKDIR/http/alice-none"
expect_eq "empty allowed groups refuses everyone" "403" "$(cat "$WORKDIR/http/alice-none.code")"
expect_contains "empty allowed groups message" "$(cat "$WORKDIR/http/alice-none.complete.json")" "not open to anyone"

# ------------------------------------------------- identity binding (rename)

# First sign-in under the "rename" issuer binds victim-sub to alice.
configure "$ISSUER_BASE/rename" '["media-users"]' '["admins"]' false rename-victim
sign_in rename-victim "$WORKDIR/http/rename-victim"
expect_eq "first sign-in binds the identity" "200" "$(cat "$WORKDIR/http/rename-victim.code")"
expect_eq "first sign-in names alice" "alice" "$(login_name "$WORKDIR/http/rename-victim")"
expect_eq "link is stored for alice" "true" "$(links_json | jq -r '[.links[] | select(.issuer == "'"$ISSUER_BASE"'/rename" and .subject == "victim-sub" and .username == "alice")] | length == 1')"

LINKS_FILE="$WORKDIR/jf/config/plugins/configurations/oidc/account-links.json"
LINKS_FILE_TEXT=$(sudo -n cat "$LINKS_FILE" 2>/dev/null || docker exec "$JF_CONTAINER" cat /config/plugins/configurations/oidc/account-links.json 2>/dev/null)
if [ -f "$LINKS_FILE" ]; then record "links are written to the plugin config directory" ok; else record "links are written to the plugin config directory" fail; fi
expect_contains "the link file contains the subject" "$LINKS_FILE_TEXT" "victim-sub"
expect_eq "the link file leaves no temporary files" "0" "$(find "$(dirname "$LINKS_FILE")" -name '*.tmp-*' | wc -l)"

# The same identity (same sub) now claims the username "bob": the stored link
# wins, and the Jellyfin username claim is ignored.
configure "$ISSUER_BASE/rename" '["media-users"]' '["admins"]' false rename-self
sign_in rename-self "$WORKDIR/http/rename-self"
expect_eq "renamed provider account still signs in" "200" "$(cat "$WORKDIR/http/rename-self.code")"
expect_eq "renamed provider account keeps its own user" "alice" "$(login_name "$WORKDIR/http/rename-self")"

# A different identity (a different sub) claiming "alice" is refused: her
# account is already bound to another identity.
configure "$ISSUER_BASE/rename" '["media-users"]' '["admins"]' false rename-thief
sign_in rename-thief "$WORKDIR/http/rename-thief"
expect_eq "claiming a linked username is refused" "403" "$(cat "$WORKDIR/http/rename-thief.code")"
expect_contains "claiming a linked username message" "$(cat "$WORKDIR/http/rename-thief.complete.json")" "already linked to a different"

# A fresh identity claiming an existing administrator is refused even though
# the group list would allow it.
configure "$ISSUER_BASE/rename" '["media-users"]' '["admins"]' false rename-boss
sign_in rename-boss "$WORKDIR/http/rename-boss"
expect_eq "first-time link to an admin is refused" "403" "$(cat "$WORKDIR/http/rename-boss.code")"
expect_eq "the administrator keeps the flag" "true" "$(is_admin "$BOSS_ID")"
expect_eq "refused attempt created no link" "0" "$(links_json | jq -r '[.links[] | select(.subject == "boss-sub")] | length')"

# A link whose user disappears is refused, not re-matched by name.
configure "$ISSUER_BASE/rename" '["media-users"]' '["admins"]' false rename-frank
sign_in rename-frank "$WORKDIR/http/rename-frank"
expect_eq "frank signs in and is linked" "200" "$(cat "$WORKDIR/http/rename-frank.code")"
expect_eq "frank is linked" "true" "$(links_json | jq -r '[.links[] | select(.subject == "frank-sub")] | length == 1')"
DELETE_CODE=$(curl -s -o /dev/null -w '%{http_code}' -X DELETE "$JF/Users/$FRANK_ID" "${ADMIN_AUTH[@]}")
expect_eq "test user frank was deleted" "204" "$DELETE_CODE"
sign_in rename-frank "$WORKDIR/http/rename-frank-gone"
expect_eq "deleted linked user is refused" "403" "$(cat "$WORKDIR/http/rename-frank-gone.code")"
expect_contains "deleted linked user message" "$(cat "$WORKDIR/http/rename-frank-gone.complete.json")" "no longer exists"
expect_eq "the dead link is shown as missing" "false" "$(links_json | jq -r '[.links[] | select(.subject == "frank-sub")][0].userExists')"

# ---------------------------------------------------- admin approval mode

# A first-time identity is not signed in and not linked: it becomes a pending
# request, and an administrator chooses the Jellyfin account.
configure "$ISSUER_BASE/approval" '["media-users"]' '["admins"]' false approval-gina true true admin-approval
sign_in approval-gina "$WORKDIR/http/appr-gina"
expect_eq "approval mode does not sign in a first-time identity" "200" "$(cat "$WORKDIR/http/appr-gina.code")"
expect_eq "approval mode returns a pending result" "true" "$(jq -r '.pending // false' "$WORKDIR/http/appr-gina.complete.json")"
expect_eq "approval mode issues no access token" "" "$(jq -r '.accessToken // empty' "$WORKDIR/http/appr-gina.complete.json")"
expect_eq "nothing is linked before approval" "0" "$(links_json | jq -r '[.links[] | select(.subject == "gina-sub")] | length')"

PENDING=$(pending_json)
PENDING_ID=$(printf '%s' "$PENDING" | jq -r '[.pending[] | select(.subject == "gina-sub")][0].id // empty')
expect_eq "pending request is listed" "gina" "$(printf '%s' "$PENDING" | jq -r '[.pending[] | select(.subject == "gina-sub")][0].username // empty')"
expect_eq "pending request carries the e-mail" "gina@example.com" "$(printf '%s' "$PENDING" | jq -r '[.pending[] | select(.subject == "gina-sub")][0].email // empty')"
expect_eq "pending request suggests the username match" "$GINA_ID" "$(printf '%s' "$PENDING" | jq -r '[.pending[] | select(.subject == "gina-sub")][0].suggestedUserId // empty')"
expect_eq "a first pending request is not linked yet" "false" "$(printf '%s' "$PENDING" | jq -r '[.pending[] | select(.subject == "gina-sub")][0].suggestedUserIsLinked // false')"
expect_eq "a first pending request has no conflicting link" "false" "$(printf '%s' "$PENDING" | jq -r '[.pending[] | select(.subject == "gina-sub")][0].suggestedUserIsLinkedToOtherSubject // false')"
if [ -n "$PENDING_ID" ]; then record "pending request has an id" ok; else record "pending request has an id" fail; fi

USERS_JSON=$(curl -s "$JF/sso/admin/users" "${ADMIN_AUTH[@]}")
expect_eq "admin user picker lists users" "true" "$(printf '%s' "$USERS_JSON" | jq -r '[.users[] | select(.username == "gina")] | length == 1')"

APPROVE_CODE=$(approve_pending "$PENDING_ID" "$GINA_ID")
expect_eq "admin approval returns 200" "200" "$APPROVE_CODE"
expect_eq "admin approval made the link" "true" "$(links_json | jq -r '[.links[] | select(.subject == "gina-sub" and .username == "gina")] | length == 1')"
expect_eq "the approved request is removed" "0" "$(pending_json | jq -r '[.pending[] | select(.subject == "gina-sub")] | length')"

sign_in approval-gina "$WORKDIR/http/appr-gina2"
expect_eq "approved user signs in" "200" "$(cat "$WORKDIR/http/appr-gina2.code")"
expect_eq "approved user is gina" "gina" "$(login_name "$WORKDIR/http/appr-gina2")"

# The rename attack in approval mode: a fresh identity claiming henry's name
# only creates a request. It gets no token and no link unless an administrator
# approves it, and this one is rejected.
configure "$ISSUER_BASE/approval" '["media-users"]' '["admins"]' false approval-thief true true admin-approval
sign_in approval-thief "$WORKDIR/http/appr-thief"
expect_eq "rename attempt is only a pending request" "true" "$(jq -r '.pending // false' "$WORKDIR/http/appr-thief.complete.json")"
expect_eq "rename attempt gets no access token" "" "$(jq -r '.accessToken // empty' "$WORKDIR/http/appr-thief.complete.json")"
expect_eq "rename attempt creates no link" "0" "$(links_json | jq -r '[.links[] | select(.subject == "thief-sub")] | length')"
THIEF_PENDING_ID=$(pending_json | jq -r '[.pending[] | select(.subject == "thief-sub")][0].id // empty')
expect_eq "rename attempt names the claimed user" "henry" "$(pending_json | jq -r '[.pending[] | select(.subject == "thief-sub")][0].username // empty')"
REJECT_CODE=$(reject_pending "$THIEF_PENDING_ID")
expect_eq "admin rejection returns 200" "200" "$REJECT_CODE"
expect_eq "the rejected request is removed" "0" "$(pending_json | jq -r '[.pending[] | select(.subject == "thief-sub")] | length')"
expect_eq "rejecting leaves the account unlinked" "0" "$(links_json | jq -r '[.links[] | select(.subject == "thief-sub")] | length')"
expect_eq "rejecting leaves henry enabled and unlinked" "true" "$(curl -s "$JF/Users/$HENRY_ID" "${ADMIN_AUTH[@]}" | jq -r '[.Policy.IsDisabled] | length == 1')"

# Approving onto an account that is already linked to another identity must be
# refused, and must not move the existing binding.
configure "$ISSUER_BASE/approval" '["media-users"]' '["admins"]' false approval-other true true admin-approval
sign_in approval-other "$WORKDIR/http/appr-other"
OTHER_PENDING_ID=$(pending_json | jq -r '[.pending[] | select(.subject == "other-sub")][0].id // empty')
BAD_APPROVE=$(approve_pending "$OTHER_PENDING_ID" "$GINA_ID")
expect_eq "approving onto a linked account is refused" "409" "$BAD_APPROVE"
expect_eq "the refusal says already linked" "already-linked" "$(jq -r '.reason // empty' "$WORKDIR/http/approve.json")"
expect_eq "the existing binding did not move" "gina-sub" "$(links_json | jq -r '[.links[] | select(.userId == "'"$GINA_ID"'")][0].subject // empty')"

# If the suggested account is linked while the request is waiting, the row
# must show that conflict: the request's immutable subject differs from the
# subject the suggested account now has.
HENRY_BLOCKER_BODY=$(jq -n --arg subject "henry-blocker-sub" --arg userId "$HENRY_ID" \
  '{subject: $subject, userId: $userId}')
HENRY_BLOCKER_CODE=$(curl -s -o "$WORKDIR/http/henry-blocker.json" -w '%{http_code}' \
  -X POST "$JF/sso/admin/link" "${ADMIN_AUTH[@]}" -d "$HENRY_BLOCKER_BODY")
expect_eq "henry can be linked while the request waits" "200" "$HENRY_BLOCKER_CODE"
WAITING=$(pending_json)
expect_eq "waiting row carries its immutable subject" "other-sub" \
  "$(printf '%s' "$WAITING" | jq -r '[.pending[] | select(.subject == "other-sub")][0].subject // empty')"
expect_eq "waiting row suggests henry" "$HENRY_ID" \
  "$(printf '%s' "$WAITING" | jq -r '[.pending[] | select(.subject == "other-sub")][0].suggestedUserId // empty')"
expect_eq "waiting row shows the suggested account as linked" "true" \
  "$(printf '%s' "$WAITING" | jq -r '[.pending[] | select(.subject == "other-sub")][0].suggestedUserIsLinked // false')"
expect_eq "waiting row shows the suggested account's subject" "henry-blocker-sub" \
  "$(printf '%s' "$WAITING" | jq -r '[.pending[] | select(.subject == "other-sub")][0].suggestedUserLinkedSubject // empty')"
expect_eq "waiting row flags a different subject" "true" \
  "$(printf '%s' "$WAITING" | jq -r '[.pending[] | select(.subject == "other-sub")][0].suggestedUserIsLinkedToOtherSubject // false')"
LINKED_APPROVE=$(approve_pending "$OTHER_PENDING_ID" "$HENRY_ID")
expect_eq "approving onto the newly linked account is refused" "409" "$LINKED_APPROVE"
expect_eq "the refusal is the already-linked conflict" "already-linked" "$(jq -r '.reason // empty' "$WORKDIR/http/approve.json")"
expect_eq "the blocker binding did not move" "henry-blocker-sub" "$(links_json | jq -r '[.links[] | select(.userId == "'"$HENRY_ID"'")][0].subject // empty')"
UNLINK_BLOCKER_BODY=$(jq -n --arg issuer "$ISSUER_BASE/approval" --arg subject "henry-blocker-sub" '{issuer: $issuer, subject: $subject}')
UNLINK_BLOCKER_CODE=$(curl -s -o /dev/null -w '%{http_code}' \
  -X POST "$JF/sso/admin/unlink" "${ADMIN_AUTH[@]}" -d "$UNLINK_BLOCKER_BODY")
expect_eq "the blocker link was removed" "200" "$UNLINK_BLOCKER_CODE"
reject_pending "$OTHER_PENDING_ID" >/dev/null

# An administrator can pre-link an account directly, then the person's first
# sign-in finds the link.
configure "$ISSUER_BASE/approval" '["media-users"]' '["admins"]' false approval-ivan true true admin-approval
ADD_LINK_BODY=$(jq -n --arg subject "ivan-sub" --arg userId "$IVAN_ID" '{subject: $subject, userId: $userId}')
ADD_LINK_CODE=$(curl -s -o "$WORKDIR/http/add-link.json" -w '%{http_code}' \
  -X POST "$JF/sso/admin/link" "${ADMIN_AUTH[@]}" -d "$ADD_LINK_BODY")
expect_eq "admin can add a link directly" "200" "$ADD_LINK_CODE"
expect_eq "the direct link was made" "true" "$(jq -r '.linked // false' "$WORKDIR/http/add-link.json")"
sign_in approval-ivan "$WORKDIR/http/appr-ivan"
expect_eq "pre-linked user signs in" "200" "$(cat "$WORKDIR/http/appr-ivan.code")"
expect_eq "pre-linked user is ivan" "ivan" "$(login_name "$WORKDIR/http/appr-ivan")"

# Unlinking accepts a trailing slash on the issuer, and the unlinked account is
# not claimable by name in approval mode: the next sign-in is a new request.
UNLINK_BODY=$(jq -n --arg issuer "$ISSUER_BASE/approval/" --arg subject "ivan-sub" '{issuer: $issuer, subject: $subject}')
UNLINK_CODE=$(curl -s -o "$WORKDIR/http/unlink.json" -w '%{http_code}' \
  -X POST "$JF/sso/admin/unlink" "${ADMIN_AUTH[@]}" -d "$UNLINK_BODY")
expect_eq "unlink accepts a trailing slash on the issuer" "200" "$UNLINK_CODE"
expect_eq "the trailing-slash unlink removed the link" "true" "$(jq -r '.removed' "$WORKDIR/http/unlink.json")"
UNLINK_MISSING_CODE=$(curl -s -o "$WORKDIR/http/unlink-missing.json" -w '%{http_code}' \
  -X POST "$JF/sso/admin/unlink" "${ADMIN_AUTH[@]}" -d "$UNLINK_BODY")
expect_eq "unlinking a missing link returns 404" "404" "$UNLINK_MISSING_CODE"
expect_eq "the not-found reason is distinct" "not-found" "$(jq -r '.reason' "$WORKDIR/http/unlink-missing.json")"

sign_in approval-ivan "$WORKDIR/http/appr-ivan2"
expect_eq "unlinked account is not claimable in approval mode" "true" "$(jq -r '.pending // false' "$WORKDIR/http/appr-ivan2.complete.json")"
expect_eq "unlinked account gets no access token" "" "$(jq -r '.accessToken // empty' "$WORKDIR/http/appr-ivan2.complete.json")"
expect_eq "unlinked account stays unlinked" "0" "$(links_json | jq -r '[.links[] | select(.subject == "ivan-sub")] | length')"
IVAN_PENDING_ID=$(pending_json | jq -r '[.pending[] | select(.subject == "ivan-sub")][0].id // empty')
reject_pending "$IVAN_PENDING_ID" >/dev/null

# ------------------------------------------------- administrator link guards

# Approving a request that is not in an administrator group onto an
# administrator account is refused: the approval click must not hand out admin
# access that the first-link guard would have denied.
configure "$ISSUER_BASE/approval" '["media-users"]' '["admins"]' false approval-boss true true admin-approval
sign_in approval-boss "$WORKDIR/http/appr-boss"
expect_eq "an administrator target is only pending" "true" "$(jq -r '.pending // false' "$WORKDIR/http/appr-boss.complete.json")"
expect_eq "the administrator account is suggested" "$BOSS_ID" \
  "$(pending_json | jq -r '[.pending[] | select(.subject == "boss2-sub")][0].suggestedUserId // empty')"
BOSS_PENDING_ID=$(pending_json | jq -r '[.pending[] | select(.subject == "boss2-sub")][0].id // empty')
ADMIN_APPROVE=$(approve_pending "$BOSS_PENDING_ID" "$BOSS_ID")
expect_eq "approving onto an administrator without an admin group is refused" "403" "$ADMIN_APPROVE"
expect_eq "the administrator approval refusal is distinct" "administrator-needs-admin-group" \
  "$(jq -r '.reason // empty' "$WORKDIR/http/approve.json")"
expect_eq "the refused administrator approval created no link" "0" \
  "$(links_json | jq -r '[.links[] | select(.subject == "boss2-sub")] | length')"
expect_eq "the refused approval left the administrator account alone" "true" "$(is_admin "$BOSS_ID")"

# The same approval is allowed when the request really is in an admin group.
configure "$ISSUER_BASE/approval" '["media-users"]' '["admins"]' false approval-owner true true admin-approval
sign_in approval-owner "$WORKDIR/http/appr-owner"
OWNER_PENDING_ID=$(pending_json | jq -r '[.pending[] | select(.subject == "owner-sub")][0].id // empty')
OWNER_APPROVE=$(approve_pending "$OWNER_PENDING_ID" "$OWNER_ID")
expect_eq "approving an admin-group request onto an administrator is allowed" "200" "$OWNER_APPROVE"
expect_eq "the administrator approval made the link" "true" \
  "$(links_json | jq -r '[.links[] | select(.subject == "owner-sub" and .userId == "'"$OWNER_ID"'")] | length == 1')"

# A direct link has no provider groups to check, so targeting an administrator
# requires the explicit confirmation flag and is refused without it.
DIRECT_ADMIN_BODY=$(jq -n --arg subject "direct-boss-sub" --arg userId "$BOSS_ID" \
  '{subject: $subject, userId: $userId}')
DIRECT_ADMIN_CODE=$(curl -s -o "$WORKDIR/http/direct-admin.json" -w '%{http_code}' \
  -X POST "$JF/sso/admin/link" "${ADMIN_AUTH[@]}" -d "$DIRECT_ADMIN_BODY")
expect_eq "a direct link to an administrator needs confirmation" "403" "$DIRECT_ADMIN_CODE"
expect_eq "the direct administrator refusal is distinct" "administrator-confirmation-required" \
  "$(jq -r '.reason // empty' "$WORKDIR/http/direct-admin.json")"
expect_eq "the refused direct link created no link" "0" \
  "$(links_json | jq -r '[.links[] | select(.subject == "direct-boss-sub")] | length')"

DIRECT_ADMIN_CONFIRMED=$(printf '%s' "$DIRECT_ADMIN_BODY" | jq '.confirmAdministrator = true')
DIRECT_ADMIN_OK=$(curl -s -o "$WORKDIR/http/direct-admin-ok.json" -w '%{http_code}' \
  -X POST "$JF/sso/admin/link" "${ADMIN_AUTH[@]}" -d "$DIRECT_ADMIN_CONFIRMED")
expect_eq "a confirmed direct administrator link is allowed" "200" "$DIRECT_ADMIN_OK"
expect_eq "the confirmed direct administrator link was made" "true" \
  "$(jq -r '.linked // false' "$WORKDIR/http/direct-admin-ok.json")"

GUARD_AUDIT=$(curl -s "$JF/sso/admin/audit" "${ADMIN_AUTH[@]}")
expect_eq "audit records the refused administrator approval" "true" \
  "$(printf '%s' "$GUARD_AUDIT" | jq -r '[.entries[] | select(.event == "approval-refused" and .detail == "AdministratorNeedsAdminGroup")] | length > 0')"
expect_eq "audit records the refused administrator link" "true" \
  "$(printf '%s' "$GUARD_AUDIT" | jq -r '[.entries[] | select(.event == "link-refused" and .detail == "AdministratorConfirmationRequired")] | length > 0')"

# ------------------------------------------------------------ Quick Connect

configure "$ISSUER_BASE/alice" '["media-users"]' '["admins"]' false

QC=$(curl -s -X POST "$JF/QuickConnect/Initiate" \
  -H 'Content-Type: application/json' \
  -H 'Authorization: MediaBrowser Client="E2E TV", Device="Living Room TV", DeviceId="e2e-tv", Version="1.0"')
QC_CODE=$(printf '%s' "$QC" | jq -r '.Code // empty')
QC_SECRET=$(printf '%s' "$QC" | jq -r '.Secret // empty')
if [ -n "$QC_CODE" ] && [ -n "$QC_SECRET" ]; then record "TV started Quick Connect" ok; else record "TV started Quick Connect" fail; fi

sign_in alice "$WORKDIR/http/link"
LINK_JAR="$WORKDIR/http/link.jar"
LINK_PAGE=$(curl -s -b "$LINK_JAR" "$JF/sso/link")
expect_contains "link page asks for a code" "$LINK_PAGE" 'id="code"'
expect_contains "link page shows the signed-in user" "$LINK_PAGE" "alice"
LINK_CSRF=$(printf '%s' "$LINK_PAGE" | sed -n 's/.*name="csrf" value="\([^"]*\)".*/\1/p' | head -1)

LOOKUP=$(curl -s -b "$LINK_JAR" -X POST "$JF/sso/link/lookup" -H 'Content-Type: application/json' -d "{\"code\":\"$QC_CODE\"}")
expect_eq "link page finds the waiting TV" "true" "$(printf '%s' "$LOOKUP" | jq -r '.found')"
expect_contains "link page names the TV" "$(printf '%s' "$LOOKUP" | jq -r '.device')" "Living Room TV"
expect_eq "link lookup reports the request age" "true" \
  "$(printf '%s' "$LOOKUP" | jq -r '(.ageSeconds | type) == "number" and .ageSeconds >= 0')"
expect_contains "link lookup formats the request age" \
  "$(printf '%s' "$LOOKUP" | jq -r '.ageText')" "Requested"
expect_eq "link lookup returns the device name and app" "true" \
  "$(printf '%s' "$LOOKUP" | jq -r '.deviceName == "Living Room TV" and .appName == "E2E TV"')"
expect_eq "a fresh request is marked fresh by the lookup" "true" \
  "$(printf '%s' "$LOOKUP" | jq -r '.fresh')"

expect_contains "a typed link page renders an empty input" "$LINK_PAGE" "value=\"\""
expect_contains "a typed link page has no URL code" "$LINK_PAGE" "const initialCode = \"\";"
expect_not_contains "a typed link page shows Continue" \
  "$LINK_PAGE" "id=\"submit-row\" class=\"row\" hidden"

BAD_CSRF=$(curl -s -b "$LINK_JAR" -o /dev/null -w '%{http_code}' -X POST "$JF/sso/link" \
  --data-urlencode "code=$QC_CODE" --data-urlencode "csrf=wrong")
expect_eq "link rejects a bad CSRF token" "400" "$BAD_CSRF"

LINK_RESULT=$(curl -s -b "$LINK_JAR" -o "$WORKDIR/http/link-result.html" -w '%{http_code}' -X POST "$JF/sso/link" \
  --data-urlencode "code=$QC_CODE" --data-urlencode "csrf=$LINK_CSRF")
expect_eq "TV link succeeds" "200" "$LINK_RESULT"
expect_contains "TV link result page" "$(cat "$WORKDIR/http/link-result.html")" "now signed in as alice"
expect_contains "a typed link page is not marked as from a URL" "$LINK_PAGE" "let codeFromUrl = false;"

QC_STATE=$(curl -s "$JF/QuickConnect/Connect?secret=$QC_SECRET")
expect_eq "TV sees the request as authenticated" "true" "$(printf '%s' "$QC_STATE" | jq -r '.Authenticated')"

QC_AUTH=$(curl -s -X POST "$JF/Users/AuthenticateWithQuickConnect" -H 'Content-Type: application/json' -d "{\"Secret\":\"$QC_SECRET\"}")
expect_eq "TV gets the linked user" "alice" "$(printf '%s' "$QC_AUTH" | jq -r '.User.Name // empty')"

# ------------------------------------------------- link URL code pre-fill

# The app hand-off opens /sso/link?code=NNNNNN. The URL only pre-fills the
# field: the server never approves anything from a GET, and the confirmation
# submit plus CSRF token are still required.
QC2=$(curl -s -X POST "$JF/QuickConnect/Initiate" \
  -H 'Content-Type: application/json' \
  -H 'Authorization: MediaBrowser Client="E2E TV", Device="Living Room TV", DeviceId="e2e-tv-2", Version="1.0"')
QC2_CODE=$(printf '%s' "$QC2" | jq -r '.Code // empty')
QC2_SECRET=$(printf '%s' "$QC2" | jq -r '.Secret // empty')
PREFILL_SIGNIN_PAGE=$(curl -s "$JF/sso/link?code=$QC2_CODE")
expect_contains "link URL carries the code through sign-in" \
  "$PREFILL_SIGNIN_PAGE" "returnUrl=%2Fsso%2Flink%3Fcode%3D$QC2_CODE"
UNKNOWN_SIGNIN_PAGE=$(curl -s "$JF/sso/link?code=000001")
expect_contains "the unsigned page carries a code without checking whether it exists" \
  "$UNKNOWN_SIGNIN_PAGE" "returnUrl=%2Fsso%2Flink%3Fcode%3D000001"
expect_eq "opening the link URL approves nothing" "false" \
  "$(curl -s "$JF/QuickConnect/Connect?secret=$QC2_SECRET" | jq -r '.Authenticated')"

PREFILL=$(curl -s -b "$LINK_JAR" "$JF/sso/link?code=$QC2_CODE")
expect_contains "signed-in link page renders an empty input" "$PREFILL" "value=\"\""
expect_not_contains "the URL code is not server-rendered into the input" "$PREFILL" "value=\"$QC2_CODE\""
expect_contains "the URL code is handed to the script" "$PREFILL" "const initialCode = \"$QC2_CODE\";"
expect_contains "a URL-supplied code is marked as from a link" "$PREFILL" "let codeFromUrl = true;"
expect_contains "a URL-supplied code hides Continue" "$PREFILL" "id=\"submit-row\" class=\"row\" hidden"
expect_contains "the URL code is checked on load" "$PREFILL" "doLookup(initialCode, true);"
expect_contains "a URL-supplied code shows the link warning" \
  "$PREFILL" "If someone sent you this link, stop."
expect_contains "the link warning names the sign-in action" \
  "$PREFILL" "Only continue if you just tapped"
PREFILL_LOOKUP=$(curl -s -b "$LINK_JAR" -X POST "$JF/sso/link/lookup" \
  -H 'Content-Type: application/json' -d "{\"code\":\"$QC2_CODE\"}")
expect_eq "a fresh URL code is fresh in the lookup" "true" \
  "$(printf '%s' "$PREFILL_LOOKUP" | jq -r '.fresh')"

BAD_CODE_PAGE=$(curl -s -b "$LINK_JAR" "$JF/sso/link?code=%3Cscript%3Ealert(1)%3C%2Fscript%3E")
expect_not_contains "an invalid code is not echoed" "$BAD_CODE_PAGE" "alert(1)"
expect_contains "an invalid code leaves the field empty" "$BAD_CODE_PAGE" "value=\"\""
expect_contains "an invalid code is not marked from a link" "$BAD_CODE_PAGE" "let codeFromUrl = false;"
expect_not_contains "an invalid code does not hide Continue" \
  "$BAD_CODE_PAGE" "id=\"submit-row\" class=\"row\" hidden"

UNKNOWN_PREFILL=$(curl -s -b "$LINK_JAR" "$JF/sso/link?code=000001")
expect_contains "an unknown URL code is not rendered in the input" "$UNKNOWN_PREFILL" "value=\"\""
expect_not_contains "an unknown URL code is not in the input value" "$UNKNOWN_PREFILL" "value=\"000001\""
expect_contains "an unknown URL code is handed to the script" \
  "$UNKNOWN_PREFILL" "const initialCode = \"000001\";"
expect_contains "the signed-in page does not reveal whether the code exists" \
  "$UNKNOWN_PREFILL" "let codeFromUrl = true;"
expect_contains "an unknown URL code hides Continue until the lookup" \
  "$UNKNOWN_PREFILL" "id=\"submit-row\" class=\"row\" hidden"
UNKNOWN_LOOKUP=$(curl -s -b "$LINK_JAR" -X POST "$JF/sso/link/lookup" \
  -H 'Content-Type: application/json' -d '{"code":"000001"}')
expect_eq "an unknown code is not found" "false" "$(printf '%s' "$UNKNOWN_LOOKUP" | jq -r '.found')"
expect_eq "an unknown code is not fresh" "false" "$(printf '%s' "$UNKNOWN_LOOKUP" | jq -r '.fresh // false')"

PREFILL_CSRF=$(printf '%s' "$PREFILL" | sed -n 's/.*name="csrf" value="\([^"]*\)".*/\1/p' | head -1)
PREFILL_RESULT=$(curl -s -b "$LINK_JAR" -X POST "$JF/sso/link" \
  --data-urlencode "code=$QC2_CODE" --data-urlencode "csrf=$PREFILL_CSRF")
expect_contains "a pre-filled code is approved only after the confirmation submit" \
  "$PREFILL_RESULT" "now signed in as alice"
expect_eq "the pre-filled code is authenticated after the submit" "true" \
  "$(curl -s "$JF/QuickConnect/Connect?secret=$QC2_SECRET" | jq -r '.Authenticated')"

USED_PREFILL=$(curl -s -b "$LINK_JAR" "$JF/sso/link?code=$QC2_CODE")
expect_contains "an already-approved URL code is not rendered in the input" "$USED_PREFILL" "value=\"\""
expect_contains "the used URL code is still handed to the script" \
  "$USED_PREFILL" "const initialCode = \"$QC2_CODE\";"
expect_contains "the signed-in page does not reveal that the code is used" \
  "$USED_PREFILL" "let codeFromUrl = true;"
USED_LOOKUP=$(curl -s -b "$LINK_JAR" -X POST "$JF/sso/link/lookup" \
  -H 'Content-Type: application/json' -d "{\"code\":\"$QC2_CODE\"}")
expect_eq "an approved code is found" "true" "$(printf '%s' "$USED_LOOKUP" | jq -r '.found')"
expect_eq "an approved code is not fresh" "false" "$(printf '%s' "$USED_LOOKUP" | jq -r '.fresh')"
expect_eq "an approved code is marked authenticated" "true" \
  "$(printf '%s' "$USED_LOOKUP" | jq -r '.alreadyAuthorized')"

# Link page without a session.
NO_SESSION=$(curl -s -o /dev/null -w '%{http_code}' -X POST "$JF/sso/link" --data-urlencode "code=123456" --data-urlencode "csrf=x")
expect_eq "link without sign-in is refused" "401" "$NO_SESSION"

# Rate limiting: many bad codes with a valid session eventually get a 429.
RATE_LIMITED=0
for i in $(seq 1 12); do
  STATUS=$(curl -s -b "$LINK_JAR" -o /dev/null -w '%{http_code}' -X POST "$JF/sso/link" \
    --data-urlencode "code=9000$(printf '%02d' "$i")" --data-urlencode "csrf=$LINK_CSRF")
  if [ "$STATUS" = "429" ]; then RATE_LIMITED=1; break; fi
done
expect_eq "link attempts are rate limited" "1" "$RATE_LIMITED"

# --------------------------------------------------------------- admin views

TEST=$(curl -s -X POST "$JF/sso/admin/test" "${ADMIN_AUTH[@]}" -d "{\"issuer\":\"$ISSUER_BASE/alice\"}")
expect_eq "test connection works" "true" "$(printf '%s' "$TEST" | jq -r '.ok')"
expect_contains "test connection finds the authorize endpoint" "$(printf '%s' "$TEST" | jq -r '.authorizationEndpoint')" "/authorize"
expect_eq "test connection reports its email_verified check" "true" "$(printf '%s' "$TEST" | jq -r 'has("advertisesEmailVerified")')"
expect_eq "test connection sees email_verified is not advertised" "false" "$(printf '%s' "$TEST" | jq -r '.advertisesEmailVerified')"
expect_contains "test connection hints to turn the requirement off" \
  "$(printf '%s' "$TEST" | jq -r '.emailVerifiedHint // empty')" "Require a verified e-mail"

BAD_TEST=$(curl -s -X POST "$JF/sso/admin/test" "${ADMIN_AUTH[@]}" -d "{\"issuer\":\"http://$MOCK_IP:9/nope\"}")
expect_contains "failed connection test explains itself" "$(printf '%s' "$BAD_TEST" | jq -r '.error')" "Could not load the discovery document"
expect_not_contains "failed connection test hides the raw exception" "$(printf '%s' "$BAD_TEST" | jq -r '.error')" "Connection refused"

LINKS=$(links_json)
expect_eq "admin link list has entries" "true" "$(printf '%s' "$LINKS" | jq -r '(.links | length) > 0')"
expect_eq "admin link list names alice" "true" "$(printf '%s' "$LINKS" | jq -r '[.links[] | select(.username == "alice")] | length > 0')"

UNLINK_BODY=$(jq -n --arg issuer "$ISSUER_BASE/rename" --arg subject "frank-sub" '{issuer: $issuer, subject: $subject}')
UNLINKED=$(curl -s -X POST "$JF/sso/admin/unlink" "${ADMIN_AUTH[@]}" -d "$UNLINK_BODY" | jq -r '.removed')
expect_eq "admin can remove a link" "true" "$UNLINKED"
expect_eq "removed link is gone" "0" "$(links_json | jq -r '[.links[] | select(.subject == "frank-sub")] | length')"
UNLINK_AGAIN=$(curl -s -X POST "$JF/sso/admin/unlink" "${ADMIN_AUTH[@]}" -d "$UNLINK_BODY" | jq -r '.removed')
expect_eq "removing a missing link reports false" "false" "$UNLINK_AGAIN"

AUDIT=$(curl -s "$JF/sso/admin/audit" "${ADMIN_AUTH[@]}")
expect_eq "audit has entries" "true" "$(printf '%s' "$AUDIT" | jq -r '(.entries | length) > 0')"
expect_eq "audit records a sign-in" "true" "$(printf '%s' "$AUDIT" | jq -r '[.entries[] | select(.event == "sign-in")] | length > 0')"
expect_eq "audit records a refusal" "true" "$(printf '%s' "$AUDIT" | jq -r '[.entries[] | select(.event == "refused")] | length > 0')"
expect_eq "audit records a TV link" "true" "$(printf '%s' "$AUDIT" | jq -r '[.entries[] | select(.event == "tv-link")] | length > 0')"
expect_eq "audit records an account link" "true" "$(printf '%s' "$AUDIT" | jq -r '[.entries[] | select(.event == "account-linked")] | length > 0')"
expect_eq "audit records an ignored username claim" "true" "$(printf '%s' "$AUDIT" | jq -r '[.entries[] | select(.event == "username-ignored")] | length > 0')"
expect_eq "audit records why a link was refused" "true" "$(printf '%s' "$AUDIT" | jq -r '[.entries[] | select(.detail == "UsernameLinkedToAnotherAccount")] | length > 0')"
expect_eq "audit records a pending request" "true" "$(printf '%s' "$AUDIT" | jq -r '[.entries[] | select(.event == "approval-requested")] | length > 0')"
expect_eq "audit records an approval" "true" "$(printf '%s' "$AUDIT" | jq -r '[.entries[] | select(.event == "approval-approved")] | length > 0')"
expect_eq "audit records a rejection" "true" "$(printf '%s' "$AUDIT" | jq -r '[.entries[] | select(.event == "approval-rejected")] | length > 0')"
expect_eq "audit records a direct link" "true" "$(printf '%s' "$AUDIT" | jq -r '[.entries[] | select(.event == "link-added")] | length > 0')"

# Leave the throwaway stack with the login-page button enabled so browser.js
# can exercise the app-shell hand-off (it needs File Transformation installed).
FINAL_BODY=$(printf '%s' "$DEFAULT_BODY" | jq '.showLoginButton = true | .firstSignInMode = "trust-username" | .confirmUnsafeFirstSignIn = true')
curl -s -X POST "$JF/sso/admin/config" "${ADMIN_AUTH[@]}" -d "$FINAL_BODY" >/dev/null
expect_eq "the stack is left with the login button enabled" "true" \
  "$(curl -s "$JF/sso/admin/config" "${ADMIN_AUTH[@]}" | jq -r '.showLoginButton')"

# ---------------------------------------------------------------- summary

echo
echo "Results: $PASS passed, $FAIL failed"
printf '%s\n' "${RESULTS[@]}" | sort > "$WORKDIR/results.txt"

if [ "$FAIL" -ne 0 ]; then
  echo "--- recent Jellyfin log ---"
  docker logs --tail 60 "$JF_CONTAINER" 2>&1
  exit 1
fi

exit 0
