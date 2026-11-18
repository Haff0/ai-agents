#!/usr/bin/env bash
# Plan 016: kiểm chứng Docker Compose trên Postgres volume trống, bằng image/runtime thật.
# Chỉ chạy trong CI để tránh xóa volume của người phát triển.
set -euo pipefail

if [[ "${CI:-}" != "true" ]]; then
  echo "Script chỉ chạy trong CI (CI=true): thao tác xóa volume thử nghiệm." >&2
  exit 2
fi

project="hrm-migrations-ci"
compose=(docker compose --project-name "$project")
# PowerShell backup/restore phải dùng cùng Compose project; nếu không Docker cố tạo lại /postgres.
export HRM_COMPOSE_PROJECT="$project"
backup_dir="" # CI-only temporary dumps; always removed by cleanup trap

cleanup() {
  local status=$?
  trap - EXIT
  if (( status != 0 )); then
    "${compose[@]}" ps || true
    "${compose[@]}" logs --no-color --tail=120 || true
  fi
  "${compose[@]}" down --volumes --remove-orphans || true
  if [[ -n "$backup_dir" ]]; then rm -rf -- "$backup_dir"; fi
  exit "$status"
}
trap cleanup EXIT

# Worker và API phải chờ job migrate thoát 0; không chỉ chờ Postgres khởi động.
"${compose[@]}" config --format json | python3 -c '
import json, sys
services = json.load(sys.stdin)["services"]
for name in ("hrm-api", "hrm-worker"):
    actual = services[name]["depends_on"]["hrm-migrate"]["condition"]
    if actual != "service_completed_successfully":
        raise SystemExit(f"{name}: migration gate bị mất ({actual})")
'

# Gỡ volume của riêng project thử nghiệm, không tái sử dụng schema từ test khác.
"${compose[@]}" down --volumes --remove-orphans
"${compose[@]}" up -d --no-build hrm-api hrm-worker

migrate_id=$("${compose[@]}" ps --all -q hrm-migrate)
[[ -n "$migrate_id" ]] || { echo "Thiếu container migrate" >&2; exit 1; }
[[ "$(docker inspect -f '{{.State.Status}}' "$migrate_id")" == "exited" ]] || {
  echo "Migrate chưa hoàn tất trước khi API/Worker được khởi động" >&2
  exit 1
}
[[ "$(docker inspect -f '{{.State.ExitCode}}' "$migrate_id")" == "0" ]] || {
  echo "Migrate thất bại" >&2
  exit 1
}

query_db() {
  "${compose[@]}" exec -T postgres psql -U "$POSTGRES_USER" -d "$POSTGRES_DB" -tAc "$1" | tr -d '[:space:]'
}

applied_before=$(query_db 'SELECT count(*) FROM "__EFMigrationsHistory"')
[[ "$applied_before" =~ ^[0-9]+$ ]] && (( applied_before > 0 )) || {
  echo "Không thấy lịch sử migration trên database mới" >&2; exit 1
}
tables_before=$(query_db "SELECT count(*) FROM information_schema.tables WHERE table_schema='public' AND table_name IN ('WorkRequests','AgentRuns','Employees','__EFMigrationsHistory')")
[[ "$tables_before" == "4" ]] || {
  echo "Thiếu bảng nghiệp vụ hoặc migration history ($tables_before/4)" >&2; exit 1
}

# Readiness phải đi qua phụ thuộc Postgres + RabbitMQ của stack thực, không chỉ HTTP liveness.
ready=false
for _ in {1..45}; do
  if curl -fsS --max-time 3 "http://127.0.0.1:${HRM_API_HTTP_PORT}/health/ready" >/dev/null; then
    ready=true
    break
  fi
  sleep 3
done
[[ "$ready" == true ]] || { echo "API không đạt readiness sau khi migrate" >&2; exit 1; }

worker_id=$("${compose[@]}" ps -q hrm-worker)
[[ -n "$worker_id" ]] && [[ "$(docker inspect -f '{{.State.Running}}' "$worker_id")" == "true" ]] || {
  echo "Worker không chạy sau khi migrate" >&2; exit 1
}

# Plan 017: Compose phải gắn workspace thành named volume ghi được bởi user non-root.
# Dọn run cũ trên volume thật khi Worker khởi động, giữ run mới + repo cache.
mount_type=$(docker inspect "$worker_id" --format '{{range .Mounts}}{{if eq .Destination "/workspaces"}}{{.Type}}{{end}}{{end}}')
[[ "$mount_type" == "volume" ]] || {
  echo "Worker không dùng named volume cho /workspaces (mount=$mount_type)" >&2; exit 1
}

# ID hợp lệ dạng GUID "N"; không có WorkRequest nào ứng với fixture này trong DB mới.
old_run=11111111111111111111111111111111
fresh_run=22222222222222222222222222222222
"${compose[@]}" exec -T hrm-worker sh -ec '
  old="/workspaces/runs/11111111111111111111111111111111"
  fresh="/workspaces/runs/22222222222222222222222222222222"
  mkdir -p "$old" "$fresh" /workspaces/repos/ci-preserve
  printf old > "$old/marker"
  printf fresh > "$fresh/marker"
  printf keep > /workspaces/repos/ci-preserve/marker
  touch -d "72 hours ago" "$old/marker" "$old"
'

# WorkspaceCleanupService chạy lần đầu khi Worker start; restart để quét fixtures đã ghi.
"${compose[@]}" restart hrm-worker
workspace_cleaned=false
for _ in {1..45}; do
  if "${compose[@]}" exec -T hrm-worker sh -ec '
      test ! -e /workspaces/runs/11111111111111111111111111111111 &&
      test -f /workspaces/runs/22222222222222222222222222222222/marker &&
      test -f /workspaces/repos/ci-preserve/marker
    ' 2>/dev/null; then
    workspace_cleaned=true
    break
  fi
  sleep 2
done
[[ "$workspace_cleaned" == true ]] || {
  echo "Workspace TTL trong Compose lỗi: run cũ chưa bị xóa hoặc dữ liệu mới/cache bị mất" >&2
  exit 1
}
echo "PASS: Compose workspace named volume; run quá hạn đã xóa, run mới và repo cache được giữ."

# Tạo lại one-shot job để chạy migration trên cùng volume lần 2.
"${compose[@]}" up --no-build --no-deps --force-recreate -d hrm-migrate
second_id=$("${compose[@]}" ps --all -q hrm-migrate)
[[ -n "$second_id" ]] || { echo "Thiếu migration job lần 2" >&2; exit 1; }
finished=false
for _ in {1..90}; do
  if [[ "$(docker inspect -f '{{.State.Status}}' "$second_id")" == "exited" ]]; then
    finished=true
    break
  fi
  sleep 1
done
[[ "$finished" == true ]] && [[ "$(docker inspect -f '{{.State.ExitCode}}' "$second_id")" == "0" ]] || {
  echo "Migration lần 2 lỗi hoặc không thoát" >&2; exit 1
}

applied_after=$(query_db 'SELECT count(*) FROM "__EFMigrationsHistory"')
tables_after=$(query_db "SELECT count(*) FROM information_schema.tables WHERE table_schema='public' AND table_name IN ('WorkRequests','AgentRuns','Employees','__EFMigrationsHistory')")
[[ "$applied_after" == "$applied_before" ]] && [[ "$tables_after" == "$tables_before" ]] || {
  echo "Lần chạy thứ hai không idempotent: migrations $applied_before -> $applied_after; tables $tables_before -> $tables_after" >&2
  exit 1
}


# Plan 018: smoke backup/restore script trên PostgreSQL thật (không chỉ pg_restore --list).
# Dữ liệu mẫu và database restore đều nằm trên Compose project CI; cleanup trap dọn sau.
command -v pwsh >/dev/null || { echo "Thiếu PowerShell 7 để chạy backup/restore trong CI" >&2; exit 1; }
backup_dir=$(mktemp -d)
"${compose[@]}" exec -T postgres psql -v ON_ERROR_STOP=1 -U "$POSTGRES_USER" -d "$POSTGRES_DB" \
  -c 'CREATE TABLE "OpsRestoreProbe" ("Id" integer PRIMARY KEY, "Value" text NOT NULL)' \
  -c "INSERT INTO \"OpsRestoreProbe\" (\"Id\", \"Value\") VALUES (1, 'one'), (2, 'two')"

pwsh -NoProfile -NonInteractive -File scripts/backup-postgres.ps1 \
  -Compose -Database "$POSTGRES_DB" -OutDir "$backup_dir" -Keep 2

# Manifest phải chứa ít nhất hai bảng chính (không chấp nhận drill khớp trên manifest rỗng).
python3 - "$backup_dir" <<'PY'
import glob, json, os, sys
paths = glob.glob(os.path.join(sys.argv[1], "*.dump.counts.json"))
if len(paths) != 1:
    raise SystemExit("Không tạo đúng một manifest cho bản sao CI")
with open(paths[0], encoding="utf-8-sig") as stream:
    counts = json.load(stream)["counts"]
if not {"WorkRequests", "AgentRuns"}.issubset(counts):
    raise SystemExit(f"Manifest thiếu bảng chính: {sorted(counts)}")
PY

# So manifest, giữ database drill đến khi xác nhận dữ liệu probe thực sự được restore.
pwsh -NoProfile -NonInteractive -File scripts/restore-postgres.ps1 \
  -Compose -Drill -KeepDrillDatabase -Database "$POSTGRES_DB" -OutDir "$backup_dir"

restored_count=$("${compose[@]}" exec -T postgres psql -v ON_ERROR_STOP=1 \
  -U "$POSTGRES_USER" -d "$POSTGRES_DB"_restorecheck -tAc \
  "SELECT count(*) FROM \"OpsRestoreProbe\" WHERE \"Value\" IN ('one', 'two');" | tr -d '[:space:]')
[[ "$restored_count" == "2" ]] || {
  echo "Restore sai dữ liệu probe: mong đợi 2, nhận $restored_count" >&2
  exit 1
}
"${compose[@]}" exec -T postgres psql -v ON_ERROR_STOP=1 \
  -U "$POSTGRES_USER" -d postgres -c "DROP DATABASE ${POSTGRES_DB}_restorecheck WITH (FORCE)"
echo "PASS: backup-postgres.ps1 và restore-postgres.ps1 -Drill trên Postgres thật; manifest và 2 bản ghi probe khớp."

echo "PASS: Compose khởi tạo schema từ volume trống; API ready, Worker running; migration chạy lại no-op ($applied_after migrations)."
