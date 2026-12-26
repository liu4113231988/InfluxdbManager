#!/usr/bin/env bash
# Test-only: no existing InfluxDB or data directory is used. Requires curl, Python 3, .NET 10 and prior Release build.
set -euo pipefail
if [[ $# != 1 ]]; then
    echo "Usage: $0 <official influxdb-1.12.3_linux_amd64.tar.gz>" >&2
    exit 2
fi
ARCHIVE="$(realpath "$1")"
echo "5649b7d4b6c4ececd98d3438719300dbf9692c3139e201df1f32fe4b03466cd7  $ARCHIVE" | sha256sum -c -
REPO="$(cd "$(dirname "$0")/../.." && pwd)"
DIR="$(mktemp -d)"
PID=""
cleanup() {
    if [[ -n "$PID" ]]; then kill "$PID" 2>/dev/null || true; wait "$PID" 2>/dev/null || true; fi
    rm -rf -- "$DIR"
}
trap cleanup EXIT
tar xzf "$ARCHIVE" -C "$DIR"
read -r PORT RPC < <(python3 - <<'PY'
import socket
a,b=socket.socket(),socket.socket()
a.bind(('127.0.0.1',0));b.bind(('127.0.0.1',0))
print(a.getsockname()[1], b.getsockname()[1])
PY
)
export INFLUXDB_REPORTING_DISABLED=true INFLUXDB_BIND_ADDRESS="127.0.0.1:$RPC" INFLUXDB_HTTP_BIND_ADDRESS="127.0.0.1:$PORT"
export INFLUXDB_META_DIR="$DIR/meta" INFLUXDB_DATA_DIR="$DIR/data" INFLUXDB_DATA_WAL_DIR="$DIR/wal" INFLUXDB_HTTP_AUTH_ENABLED=true
"$DIR/influxdb-1.12.3/influxd" -config "$DIR/influxdb-1.12.3/influxdb.conf" >"$DIR/influx.log" 2>&1 &
PID=$!
url="http://127.0.0.1:$PORT"
ready=0
for i in $(seq 1 60); do
    if ! kill -0 "$PID" 2>/dev/null; then cat "$DIR/influx.log" >&2; exit 1; fi
    if curl -fsS --noproxy '*' --max-time 1 "$url/ping" >/dev/null 2>&1; then ready=1; break; fi
    sleep 0.2
done
[[ "$ready" == 1 ]] || { cat "$DIR/influx.log" >&2; exit 1; }
kill -0 "$PID"
check_json() { python3 -c 'import json,sys;d=json.load(sys.stdin);assert not d.get("error") and all(not r.get("error") for r in d["results"]),d'; }
q() {
    kill -0 "$PID"
    curl -fsS --noproxy '*' --max-time 10 --user fixture_admin:fixture_admin_pw -X POST --data-urlencode "q=$1" "$url/query" | check_json
}
curl -fsS --noproxy '*' --max-time 10 -X POST --data-urlencode "q=CREATE USER fixture_admin WITH PASSWORD 'fixture_admin_pw' WITH ALL PRIVILEGES" "$url/query" | check_json
q 'CREATE DATABASE allowed_db'
q 'CREATE DATABASE forbidden_db'
q "CREATE USER fixture_reader WITH PASSWORD 'fixture_reader_pw'"
q 'GRANT READ ON allowed_db TO fixture_reader'
curl -fsS --noproxy '*' --max-time 10 -u fixture_admin:fixture_admin_pw -X POST --data-binary 'fixture_measurement,site=alpha value=1i' "$url/write?db=allowed_db"
curl -fsS --noproxy '*' --max-time 10 -u fixture_admin:fixture_admin_pw -X POST --data-binary 'not_visible value=2i' "$url/write?db=forbidden_db"
python3 - <<'PYTHON' | curl -fsS --noproxy '*' --max-time 10 -u fixture_admin:fixture_admin_pw -X POST --data-binary @- "$url/write?db=allowed_db"
for i in range(450):
    print(f"stream_measurement,site={'alpha' if i%2==0 else 'beta'} value={i}i {1700000000000000000+i*1000000}")
PYTHON
cd "$REPO"
dotnet run --project tests/InfluxdbManager.SmokeTests -c Release --no-build -- --influx-fixture "$PORT"
