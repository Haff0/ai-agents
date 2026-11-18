#!/usr/bin/env bash
# Kiểm thử scope-guard.sh bằng repo git tạm: trong scope => 0, ngoài scope => 1, thiếu package => 2.
set -uo pipefail

guard="$(cd "$(dirname "$0")" && pwd)/scope-guard.sh"
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
cd "$tmp"

git init -q -b main .
git config user.email t@t && git config user.name t
mkdir -p director/work-packages/001 src/Hrm.Domain/Sub src/Hrm.Api
cat > director/work-packages/001/PKG-001.md <<'EOF'
---
id: PKG-001
files_scope:
  - src/Hrm.Domain/**
  - tests/**/*Domain*.cs   # chú thích cuối dòng
read_scope:
  - src/Hrm.Api/**
branch: ai/001/PKG-001
---
# Mục tiêu
EOF
echo a > src/Hrm.Api/A.cs
git add -A && git commit -qm base

fail=0
expect() { # expect <mã mong đợi> <mô tả>
  local want="$1" desc="$2" got
  "$guard" "$BRANCH" main "$tmp" > /dev/null 2>&1; got=$?
  if [[ "$got" == "$want" ]]; then echo "ok   - $desc"; else echo "FAIL - $desc (got $got, want $want)"; fail=1; fi
}

BRANCH=ai/001/PKG-001
git checkout -q -b ai/001/PKG-001
echo x > src/Hrm.Domain/Sub/New.cs
mkdir -p tests/Unit && echo y > tests/Unit/FooDomainTests.cs
git add -A && git commit -qm in-scope
expect 0 "file trong scope (** và pattern lồng) => đạt"

echo z >> src/Hrm.Api/A.cs
git add -A && git commit -qm out-of-scope
expect 1 "ghi vào read_scope/ngoài scope => fail"

BRANCH=ai/001/PKG-999
expect 2 "thiếu work package => lỗi cấu hình"

BRANCH=feature/abc
expect 0 "nhánh không phải ai/* => bỏ qua"

exit $fail
