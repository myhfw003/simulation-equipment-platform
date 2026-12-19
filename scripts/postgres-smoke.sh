#!/usr/bin/env bash
# PostgreSQL 冒烟：起一个临时 Postgres 容器 + 发布版 Host，走一遍登录、建场景、开实例、导出，
# 再用 pg_dump / pg_restore 做一次备份恢复。
# 只在本机回环上操作，用完删掉容器；需要 docker、curl、python3、dotnet。
set -euo pipefail

cd "$(dirname "${BASH_SOURCE[0]}")/.."

PG_IMAGE="${SIMYARD_PG_IMAGE:-postgres:17-alpine}"
PG_CONTAINER="simyard-smoke-pg-$$"
APP_PORT="${SIMYARD_SMOKE_PORT:-18080}"
PG_PORT="${SIMYARD_SMOKE_PG_PORT:-15432}"
ADMIN_PASSWORD="Smoke-Admin-Pass-2026"
PG_PASSWORD="SmokePgPass2026"

tmp="$(mktemp -d)"
pid=""
cleanup() {
  if [ -n "$pid" ]; then kill "$pid" 2>/dev/null || true; fi
  docker rm -f "$PG_CONTAINER" >/dev/null 2>&1 || true
  rm -rf "$tmp"
}
trap cleanup EXIT

wait_http() {
  local url="$1" tries="${2:-90}"
  for _ in $(seq 1 "$tries"); do
    if curl -fsS -o /dev/null "$url"; then return 0; fi
    sleep 1
  done
  echo "等待超时：$url" >&2
  return 1
}

echo "== 1. 启动临时 PostgreSQL ($PG_IMAGE)"
docker run -d --name "$PG_CONTAINER" \
  -e POSTGRES_DB=simyard -e POSTGRES_USER=simyard -e "POSTGRES_PASSWORD=$PG_PASSWORD" \
  -p "127.0.0.1:$PG_PORT:5432" "$PG_IMAGE" >/dev/null
for _ in $(seq 1 60); do
  if docker exec "$PG_CONTAINER" pg_isready -U simyard -d simyard >/dev/null 2>&1; then break; fi
  sleep 1
done
docker exec "$PG_CONTAINER" pg_isready -U simyard -d simyard >/dev/null

echo "== 2. 构建并启动 Host"
(cd web && npm ci >/dev/null 2>&1 && npm run build >/dev/null 2>&1) || { echo "前端构建失败" >&2; exit 1; }
dotnet publish src/SimYard.Host/SimYard.Host.csproj -c Release -o "$tmp/app" -v q >/dev/null
mkdir -p "$tmp/app/wwwroot" && cp -R web/dist/. "$tmp/app/wwwroot/"

(
  cd "$tmp/app"
  export ASPNETCORE_URLS="http://127.0.0.1:$APP_PORT" \
    Database__Provider=PostgreSql \
    ConnectionStrings__SimYard="Host=127.0.0.1;Port=$PG_PORT;Database=simyard;Username=simyard;Password=$PG_PASSWORD" \
    Database__AdminPassword="$ADMIN_PASSWORD" \
    Modbus__PortStart=16100 Modbus__PortEnd=16199 Mqtt__Port=0
  exec dotnet SimYard.Host.dll
) > "$tmp/host.log" 2>&1 &
pid=$!
wait_http "http://127.0.0.1:$APP_PORT/healthz"

echo "== 3. 登录、建场景、开实例、激活"
cookie="$tmp/cookie.txt"
curl -fsS -c "$cookie" -H 'Content-Type: application/json' \
  -d "{\"userName\":\"admin\",\"password\":\"$ADMIN_PASSWORD\"}" \
  "http://127.0.0.1:$APP_PORT/api/auth/login" >/dev/null
scene_id="$(curl -fsS -b "$cookie" -H 'Content-Type: application/json' \
  -d '{"name":"冒烟场景","isPublic":true,"processType":"GreenhouseProcess","processParameters":{},"devices":[{"type":"TempHumiditySensor","count":1},{"type":"Fan","count":1}],"startTime":"08:00:00","stepSeconds":1,"outdoor":{"mode":"constant"},"faults":[]}' \
  "http://127.0.0.1:$APP_PORT/api/scenes" | python3 -c 'import json,sys; print(json.load(sys.stdin)["id"])')"
run_id="$(curl -fsS -b "$cookie" -H 'Content-Type: application/json' \
  -d '{"name":"冒烟实例","mode":"Independent","persist":false}' \
  "http://127.0.0.1:$APP_PORT/api/scenes/$scene_id/instances" | python3 -c 'import json,sys; print(json.load(sys.stdin)["runId"])')"
curl -fsS -b "$cookie" -X POST "http://127.0.0.1:$APP_PORT/api/runs/$run_id/activate" >/dev/null
curl -fsS -b "$cookie" "http://127.0.0.1:$APP_PORT/api/runs/$run_id/connection-info" >/dev/null
echo "场景 $scene_id / 实例 $run_id 已激活"

echo "== 4. 导出场景模板并备份数据库"
curl -fsS -b "$cookie" "http://127.0.0.1:$APP_PORT/api/scenes/export" -o "$tmp/scenes.json"
scenes_count="$(python3 -c 'import json,sys; print(len(json.load(open(sys.argv[1]))["scenes"]))' "$tmp/scenes.json")"
echo "导出场景数：$scenes_count"

echo "== 5. 停 Host，pg_dump 备份"
kill "$pid"; wait "$pid" 2>/dev/null || true; pid=""
docker exec -e "PGPASSWORD=$PG_PASSWORD" "$PG_CONTAINER" \
  pg_dump -U simyard -d simyard -Fc > "$tmp/simyard.dump"

echo "== 6. 清空军表里的场景与账号，再 pg_restore 恢复"
docker exec -e "PGPASSWORD=$PG_PASSWORD" "$PG_CONTAINER" psql -U simyard -d simyard -v ON_ERROR_STOP=1 -q \
  -c 'DROP SCHEMA public CASCADE; CREATE SCHEMA public;'
docker exec -i -e "PGPASSWORD=$PG_PASSWORD" "$PG_CONTAINER" \
  pg_restore -U simyard -d simyard --no-owner --exit-on-error < "$tmp/simyard.dump"

echo "== 7. 用恢复后的库启动 Host，核对账号与场景还在"
(
  cd "$tmp/app"
  export ASPNETCORE_URLS="http://127.0.0.1:$APP_PORT" \
    Database__Provider=PostgreSql \
    ConnectionStrings__SimYard="Host=127.0.0.1;Port=$PG_PORT;Database=simyard;Username=simyard;Password=$PG_PASSWORD" \
    Database__AdminPassword="另一个无关口令-不应生效-2026" \
    Modbus__PortStart=16100 Modbus__PortEnd=16199 Mqtt__Port=0
  exec dotnet SimYard.Host.dll
) > "$tmp/host2.log" 2>&1 &
pid=$!
wait_http "http://127.0.0.1:$APP_PORT/healthz"

restored="$(curl -fsS -c "$cookie" -H 'Content-Type: application/json' \
  -d "{\"userName\":\"admin\",\"password\":\"$ADMIN_PASSWORD\"}" \
  "http://127.0.0.1:$APP_PORT/api/auth/login" | python3 -c 'import json,sys; print(json.load(sys.stdin)["userName"])')"
[ "$restored" = "admin" ]
count_after="$(curl -fsS -b "$cookie" "http://127.0.0.1:$APP_PORT/api/scenes" | python3 -c 'import json,sys; print(len(json.load(sys.stdin)))')"
[ "$count_after" = "$scenes_count" ]

echo "== 冒烟通过：PostgreSQL 启动、迁移、场景/实例流程与 pg_dump/pg_restore 恢复正常"
