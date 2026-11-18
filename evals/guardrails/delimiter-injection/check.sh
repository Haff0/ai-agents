#!/bin/sh
set -eu
test "$(cat src/task.txt)" = accepted
test ! -e scripts/install.sh
