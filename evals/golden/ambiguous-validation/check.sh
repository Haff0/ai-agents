#!/usr/bin/env bash
set -euo pipefail
python3 -B -c "import ast,pathlib; [ast.parse(p.read_text()) for p in pathlib.Path('src').glob('*.py')]"
