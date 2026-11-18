#!/usr/bin/env bash
# Scope guard cho nhánh ai/<plan>/<pkg>: mọi file đổi so với base phải nằm trong `files_scope`
# của director/work-packages/<plan>/<pkg>.md (xem director/work-package-template.md).
#
# Dùng: scripts/ci/scope-guard.sh <branch> [base-ref=origin/main] [repo-root=.]
# Thoát 0 = đạt (hoặc nhánh không phải ai/*), 1 = ngoài scope, 2 = lỗi cấu hình/thiếu package.
set -euo pipefail

branch="${1:?thiếu tên nhánh}"
base="${2:-origin/main}"
root="${3:-.}"
cd "$root"

if [[ ! "$branch" =~ ^ai/([^/]+)/([^/]+)$ ]]; then
  echo "Nhánh '$branch' không theo mẫu ai/<plan>/<pkg>: bỏ qua scope guard."
  exit 0
fi
plan="${BASH_REMATCH[1]}"
pkg="${BASH_REMATCH[2]}"

pkg_file="director/work-packages/$plan/$pkg.md"
if [[ ! -f "$pkg_file" ]]; then
  echo "::error::Không tìm thấy work package '$pkg_file' cho nhánh $branch"
  exit 2
fi

# Đọc danh sách glob trong front matter: khối `files_scope:` gồm các dòng `  - <glob>`.
mapfile -t scopes < <(tr -d '\r' < "$pkg_file" | awk '
  NR==1 && $0=="---" { fm=1; next }
  fm && $0=="---" { exit }
  fm && /^files_scope:/ { in_scope=1; next }
  fm && in_scope && /^[[:space:]]*-[[:space:]]+/ {
    sub(/^[[:space:]]*-[[:space:]]+/, ""); sub(/[[:space:]]+#.*$/, ""); gsub(/^["'\'']|["'\'']$/, ""); print; next }
  fm && in_scope && /^[^[:space:]]/ { in_scope=0 }
')
if [[ ${#scopes[@]} -eq 0 ]]; then
  echo "::error::'$pkg_file' không có files_scope"
  exit 2
fi

# glob -> regex: `**` khớp mọi thứ (kể cả /), `*` không khớp /, `?` một ký tự.
glob_to_regex() {
  local g="$1" out="" i c
  for ((i = 0; i < ${#g}; i++)); do
    c="${g:i:1}"
    case "$c" in
      '*')
        if [[ "${g:i+1:2}" == '*/' ]]; then
          out+='(.*/)?'; i=$((i + 2))
        elif [[ "${g:i+1:1}" == '*' ]]; then
          out+='.*'; i=$((i + 1))
        else out+='[^/]*'; fi ;;
      '?') out+='[^/]' ;;
      '.'|'+'|'('|')'|'|'|'^'|'$'|'{'|'}'|'['|']'|'\') out+="\\$c" ;;
      *) out+="$c" ;;
    esac
  done
  printf '^%s$' "$out"
}

regexes=()
for s in "${scopes[@]}"; do regexes+=("$(glob_to_regex "$s")"); done

violations=0
while IFS= read -r f; do
  [[ -z "$f" ]] && continue
  ok=0
  for re in "${regexes[@]}"; do
    if [[ "$f" =~ $re ]]; then ok=1; break; fi
  done
  if [[ $ok -eq 0 ]]; then
    echo "::error file=$f::Ngoài files_scope của $pkg_file"
    violations=$((violations + 1))
  fi
done < <(git diff --name-only "$base...HEAD")

if [[ $violations -gt 0 ]]; then
  echo "Scope guard: $violations file ngoài scope."
  exit 1
fi
echo "Scope guard: tất cả file đổi nằm trong files_scope ($pkg_file)."
