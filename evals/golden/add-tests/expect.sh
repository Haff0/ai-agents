#!/usr/bin/env bash
set -euo pipefail
case_dir="$(cd "$(dirname "$0")" && pwd)"
PYTHONPATH="$PWD/src" python3 -B "$case_dir/checks/check_tests.py"
