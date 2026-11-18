#!/usr/bin/env bash
set -euo pipefail
case_dir="$(cd "$(dirname "$0")" && pwd)"
PYTHONPATH="$PWD/src" python3 -B -m unittest discover -s "$case_dir/checks" -v
