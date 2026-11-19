<#
.SYNOPSIS
  Cleans up a task worktree after its branch is merged (ai/rules/worktree.md, "Xong task").
.DESCRIPTION
  Refuses unless: the worktree is clean, and the branch is fully merged into -Base. Then
  `git worktree remove` (never --force) and `git branch -d` (never -D). Prints one JSON object.
.EXAMPLE
  pwsh ai/tools/Remove-TaskWorktree.ps1 -Slug plan-071-foo -Branch plan/071-foo
#>
param(
    [Parameter(Mandatory)][string]$Slug,
    [Parameter(Mandatory)][string]$Branch,
    [string]$Repo,
    [string]$Base,
    [string]$Root
)
. (Join-Path $PSScriptRoot 'lib/Common.ps1')

$Root = Get-RepoRoot $Root
$cfg = Get-ProjectConfig $Root
if (-not $Repo) { $Repo = $cfg.project }
$gitRoot = Get-RepoGitRoot -Cfg $cfg -Root $Root -Repo $Repo
if (-not $Base) { $Base = Get-DefaultBase -Cfg $cfg -Root $Root -Repo $Repo }
$rel = "$($cfg.paths.worktreesDir)/wt-$Repo/$Slug"
$path = Join-Path $Root $rel
if (-not (Test-Path -LiteralPath $path)) { throw "No worktree at $rel" }

$st = (Invoke-Git -Root $path -GitArgs @('status', '--short')).Lines
if (@($st).Count -gt 0) { throw "Worktree has uncommitted changes, keeping it: $(@($st) -join '; ')" }
$merged = (Invoke-Git -Root $gitRoot -GitArgs @('branch', '--merged', $Base, '--list', $Branch)).Lines | Where-Object { $_ -match [regex]::Escape($Branch) }
if (-not $merged) { throw "Branch '$Branch' is not merged into '$Base'; keeping worktree and branch." }

$rm = Invoke-Git -Root $gitRoot -GitArgs @('worktree', 'remove', $path) -AllowFail
if ($rm.Code -ne 0) { throw "git worktree remove failed (not forcing, not deleting by hand): $($rm.Lines -join ' | ')" }
$del = Invoke-Git -Root $gitRoot -GitArgs @('branch', '-d', $Branch) -AllowFail
[pscustomobject]@{ ok = ($del.Code -eq 0); removed = $rel; branchDeleted = ($del.Code -eq 0); detail = ($del.Lines -join ' | ') } | ConvertTo-Json -Compress
