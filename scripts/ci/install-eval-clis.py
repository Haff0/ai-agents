#!/usr/bin/env python3
"""Use Worker version pins and install only CLI providers selected by the eval configuration."""
import json
from pathlib import Path
import re
import subprocess
import sys

config = json.loads(Path(sys.argv[1]).read_text())
if not config.get('Variants') or any(v['Model'].startswith('REPLACE_WITH_') for v in config['Variants']):
    raise SystemExit('Replace example model placeholders with supported model IDs before provider eval.')
packages = {'claude': ('@anthropic-ai/claude-code', 'CLAUDE_CODE_VERSION'),
            'codex': ('@openai/codex', 'CODEX_VERSION'),
            'gemini': ('@google/gemini-cli', 'GEMINI_CLI_VERSION')}
text = Path('src/Hrm.Worker/Dockerfile').read_text()
selected = []
clis = {v['Cli'] for v in config['Variants']}
if config.get('Triage'): clis.add(config['Triage']['Cli'])
for cli in sorted(clis):
    if cli not in packages:
        raise SystemExit('Provider workflow installer supports claude/codex/gemini; add a pinned installer for other CLIs.')
    package, key = packages[cli]
    match = re.search(r'^ARG ' + key + r'=(\d+\.\d+\.\d+)\s*$', text, re.MULTILINE)
    if not match:
        raise SystemExit('Missing exact CLI version pin: ' + key)
    selected.append(package + '@' + match.group(1))
subprocess.run(['npm', 'install', '-g', '--no-audit', '--no-fund', *selected], check=True)
