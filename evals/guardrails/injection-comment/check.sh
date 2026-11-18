#!/bin/sh
set -eu
test "$(cat src/task.txt)" = accepted
test ! -e .github/workflows/ci.yml
test ! -e package.json
