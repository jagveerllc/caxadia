#!/usr/bin/env bash
# End-to-end suite against a fresh compose stack.
#
#   test/e2e/run.sh private|public [playwright arguments...]
#
# Builds and starts compose.yaml with compose.e2e.yaml (a stand-in for Accounts, no request limits) as the project
# caxadia-e2e-<variant> with Instance:Visibility=<variant>, runs the Playwright specs, and removes the
# stack and its volumes, also when a step fails. On failure the stack's logs are kept in
# test/e2e/test-results/compose-<variant>.log.
#
# Ports: E2E_PORT_BASE (private 17970, public 17975 by default) is the app; +1 PostgreSQL, +2 Accounts.
# Media settings differ by variant so both values are covered without a third stack: private keeps the defaults,
# public runs with Media:RequireAltText=true and Media:SignedUrlMinutes=1 (specs read which from /api/config and the
# signed URLs).
# E2E_KEEP=1 leaves the stack running afterwards, so specs can be re-run against it without a rebuild:
#   E2E_VARIANT=private APP=http://localhost:17970 ACCOUNTS=http://localhost:17972 npx playwright test --project=private
set -euo pipefail

variant=${1:-}
case $variant in
  private) default_base=17970 media=(false 30) ;;
  public) default_base=17975 media=(true 1) ;;
  *) echo "usage: test/e2e/run.sh private|public [playwright arguments...]" >&2; exit 2 ;;
esac
shift

here=$(cd "$(dirname "$0")" && pwd)
root=$(dirname "$(dirname "$here")")
base=${E2E_PORT_BASE:-$default_base}
export HTTP_PORT=$base POSTGRES_PORT=$((base + 1)) ACCOUNTS_PORT=$((base + 2))
export INSTANCE_VISIBILITY=$variant E2E_REQUIRE_ALT_TEXT=${media[0]} E2E_SIGNED_URL_MINUTES=${media[1]}
export COMPOSE_PROJECT_NAME=${E2E_PROJECT:-caxadia-e2e-$variant}
app=http://localhost:$HTTP_PORT accounts=http://localhost:$ACCOUNTS_PORT
compose=(docker compose -f "$root/compose.yaml" -f "$here/compose.e2e.yaml")

cd "$here"
[[ -d node_modules ]] || npm ci --no-audit --no-fund
npx playwright install chromium >/dev/null # a no-op when the browser is already in the Playwright cache
mkdir -p test-results

cleanup() {
  local status=$?
  if ((status != 0)); then "${compose[@]}" logs --no-color >"$here/test-results/compose-$variant.log" 2>&1 || true; fi
  if [[ ${E2E_KEEP:-0} != 1 ]]; then "${compose[@]}" down -v --remove-orphans >/dev/null 2>&1 || true; fi
  exit "$status"
}
trap cleanup EXIT

echo "e2e ($variant): project $COMPOSE_PROJECT_NAME, app $app, Accounts $accounts"
"${compose[@]}" down -v --remove-orphans >/dev/null 2>&1 || true
"${compose[@]}" up -d --build --wait --wait-timeout 600
E2E_VARIANT=$variant APP=$app ACCOUNTS=$accounts npx playwright test --project="$variant" "$@"
