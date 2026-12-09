# Thin wrapper so an AI CLI that allows shell commands only by command name (Copilot: --allow-tool 'shell(ai-git:*)')
# can run git through the gateway and nothing else: `ai-git -C <repo> <git command> ...`.
# Invoke-AiWorker.ps1 puts this folder first on the worker's PATH. All rules stay in Invoke-Git.ps1.
pwsh -NoProfile -File (Join-Path $PSScriptRoot '..\Invoke-Git.ps1') @args
exit $LASTEXITCODE
