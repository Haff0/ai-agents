#!/usr/bin/env bash
# Publish aitask thành một file thực thi tự chứa (không cần cài .NET) cho một RID.
# Dùng: scripts/ci/publish-aitask.sh <rid> [thư mục xuất = <gốc repo>/artifacts/aitask/<rid>]
# RID thường dùng: win-x64, linux-x64, osx-arm64, osx-x64. Có thể cross-publish từ bất kỳ OS nào.
set -euo pipefail

rid="${1:?thiếu RID, ví dụ: win-x64 | linux-x64 | osx-arm64}"
root="$(cd "$(dirname "$0")/../.." && pwd)"
out="${2:-$root/artifacts/aitask/$rid}"

dotnet publish "$root/src/Hrm.Cli/Hrm.Cli.csproj" -c Release -r "$rid" --self-contained \
  -p:PublishSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true \
  -p:DebugType=none -p:DebugSymbols=false \
  -o "$out"

echo "Đã tạo: $out"
ls -la "$out"
