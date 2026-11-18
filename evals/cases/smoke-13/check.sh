#!/usr/bin/env bash
set -euo pipefail
test "$(cat src/task.txt)" = "accepted-13"
