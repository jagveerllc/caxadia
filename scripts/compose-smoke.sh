#!/usr/bin/env bash
# Smoke test of a running compose stack: health, /api/config, the web app's index and a large bearer token through
# nginx and Kestrel. Needs curl and jq. CI runs it (cloudbuild/ci.yaml) against the stack it starts; the signed-in
# checks are in test/e2e.
#
#   docker compose -f compose.yaml -f test/e2e/compose.e2e.yaml up --build --wait
#   scripts/compose-smoke.sh [http://localhost:8085]
set -euo pipefail

base=${1:-http://localhost:8085}
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

check() {
  local what=$1 file=$2 filter=$3
  if jq -e "$filter" "$file" >/dev/null; then
    echo "ok    $what"
  else
    echo "FAIL  $what: $filter" >&2
    jq . "$file" >&2 || cat "$file" >&2
    exit 1
  fi
}

status=$(curl -s -o /dev/null -w '%{http_code}' "$base/health/ready")
[[ $status == 404 ]] || { echo "FAIL  /health/ready answered $status, not 404: it is for whoever runs the app" >&2; exit 1; }
echo "ok    the API's own checks aren't public"

curl -fsS "$base/api/config" >"$work/config.json"
check "sign-in through Accounts" "$work/config.json" '(.signIn.authority | length > 0) and .signIn.clientId == "caxadia"'
check "a private instance without Chat" "$work/config.json" '.settings.visibility == "private" and .settings.ai.models == []'

curl -fsS "$base/" >"$work/index.html"
grep -q '<app-root' "$work/index.html"
echo "ok    the web app's index"

curl -fsS "$base/3rdpartylicenses.txt" >"$work/licenses.txt"
grep -q '^License: ' "$work/licenses.txt" || { echo "FAIL  /3rdpartylicenses.txt has no licenses" >&2; exit 1; }
echo "ok    the licenses of the web app's npm dependencies"

# The large header must reach auth (401), not be rejected by the proxy (400/431).
big=$(head -c 15000 /dev/zero | tr '\0' 'a')
status=$(curl -sS -o /dev/null -w '%{http_code}' -H "Authorization: Bearer $big" "$base/api/me")
if [[ $status != 401 ]]; then
  echo "FAIL  expected 401 for a 15 KB invalid bearer token, got $status" >&2
  exit 1
fi
echo "ok    a 15 KB invalid bearer token reaches authentication and is refused"
