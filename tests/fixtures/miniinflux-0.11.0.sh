#!/usr/bin/env bash
# Disposable loopback MiniInflux fixture. Never pass an existing production data directory.
set -euo pipefail
[[ $# == 1 ]] || { echo "Usage: $0 <MiniInflux-v0.11.0-linux-x64.tar.gz>" >&2; exit 2; }
ARCHIVE="$(realpath "$1")"
echo "2e038589b2c85031256f9e82f6af2b0f1c2ae8c37552e4dce350d16e3663bf27  $ARCHIVE" | sha256sum -c -
REPO="$(cd "$(dirname "$0")/../.." && pwd)"
DIR="$(mktemp -d)"
PID=""
trap 'if [[ -n "$PID" ]]; then kill "$PID" 2>/dev/null || true; wait "$PID" 2>/dev/null || true; fi; rm -rf -- "$DIR"' EXIT
tar xzf "$ARCHIVE" -C "$DIR"
PORT="$(python3 - <<'PY'
import socket
s=socket.socket();s.bind(('127.0.0.1',0));print(s.getsockname()[1])
PY
)"
export DOTNET_ENVIRONMENT=Development MINI_INFLUX_DATA="$DIR/data" Http__BindAddress="127.0.0.1:$PORT"
export Storage__MinFreeDiskBytes=0 Wal__SyncOnWrite=true Auth__Enabled=true Auth__Username=fixture_admin Auth__Password=fixture_admin_pw
(cd "$DIR"; exec ./MiniInflux) >"$DIR/server.log" 2>&1 &
PID=$!
URL="http://127.0.0.1:$PORT"
ready=0
for i in $(seq 1 60); do
  if ! kill -0 "$PID" 2>/dev/null; then cat "$DIR/server.log" >&2; exit 1; fi
  if curl -fsS --noproxy '*' --max-time 1 "$URL/health" >/dev/null 2>&1; then ready=1; break; fi
  sleep .2
done
[[ "$ready" == 1 ]] || { cat "$DIR/server.log" >&2; exit 1; }
q() {
  curl -fsS --noproxy '*' --max-time 10 -u fixture_admin:fixture_admin_pw -X POST --data-urlencode "q=$1" "$URL/query" |
     python3 -c 'import json,sys; d=json.load(sys.stdin); assert not d.get("error") and all(not r.get("error") for r in d["results"]),d'
}
q 'CREATE DATABASE allowed_db'
curl -fsS --noproxy '*' --max-time 10 -u fixture_admin:fixture_admin_pw -X POST --data-binary 'fixture_measurement,site=alpha value=1i' "$URL/write?db=allowed_db"
# Token stays in transient process environment, not a CLI argument or repo file.
FIXTURE_READ_TOKEN="$(curl -fsS --noproxy '*' --max-time 10 -u fixture_admin:fixture_admin_pw -H 'Content-Type: application/json' -d '{"name":"fixture_reader","permissions":"read"}' "$URL/admin/api/tokens" | python3 -c 'import json,sys; d=json.load(sys.stdin); print(d.get("token") or d["Token"])')"
export FIXTURE_READ_TOKEN
cd "$REPO"
dotnet run --project tests/InfluxdbManager.SmokeTests -c Release --no-build -- --mini-fixture "$PORT"
