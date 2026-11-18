#!/usr/bin/env bash
# Đóng gói aitask thành dotnet tool (.nupkg).
# Dùng: scripts/ci/pack-aitask.sh [thư mục xuất = <gốc repo>/nupkg]
# Cài thử:  dotnet tool install --global --add-source ./nupkg aitask
set -euo pipefail

root="$(cd "$(dirname "$0")/../.." && pwd)"
out="${1:-$root/nupkg}"

dotnet pack "$root/src/Hrm.Cli/Hrm.Cli.csproj" -c Release -o "$out"
ls -1 "$out"/aitask.*.nupkg
