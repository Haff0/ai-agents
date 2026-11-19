# Entry point for the daily-lessons-distill routine. Scheduled and manual runs both call this script.
# Usage: pwsh -NoProfile -File <workspace-root>\.claude\routines\daily-lessons-distill\run.ps1
$ErrorActionPreference = 'Stop'

# The workspace root is the repository that contains this script (three levels up), so the routine works wherever the repo is cloned.
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..\..')).Path
$skill = Join-Path $root '.claude\routines\daily-lessons-distill\SKILL.md'
if (-not (Test-Path $skill)) {
    Write-Error "Missing routine file: $skill"
    exit 1
}

$prompt = "Read the file $skill and follow all of its instructions exactly (ignore the frontmatter). The working directory is $root. If the file cannot be read, stop and report the error. Write the final report in Vietnamese."

Set-Location $root

# Allow only what the routine needs: read files, and edit/write documentation/lessons.
claude -p $prompt `
    --permission-mode acceptEdits `
    --allowedTools 'Read' 'Edit(documentation/lessons/**)' 'PowerShell(Test-Path:*)' 'PowerShell(Get-Content:*)'
exit $LASTEXITCODE
