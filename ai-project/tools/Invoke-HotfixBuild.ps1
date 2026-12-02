<#
.SYNOPSIS
  Builds a hotfix/prelive/release task worktree when it diverges from local/fast-build (after user approval).
.DESCRIPTION
  Normal dev-based task branches MUST build in worktree/wt-<Repo>/fast-build-<task> via Start-FastBuild.ps1.
  This wrapper exists only for hotfix/prelive/release branches whose base or TargetFramework diverges from
  local/fast-build. It refuses normal feature/bugfix/dev branches and main checkouts, prints TargetFramework
  and divergence facts, and runs dotnet build with /p:GenerateDocumentationFile=false so BoApi.xml stays clean.
.EXAMPLE
  pwsh -NoProfile -File ai-project/tools/Invoke-HotfixBuild.ps1 -Worktree worktree/wt-Ticketing/dep-348 -Reason "hotfix/cadw/DEP-348 is netcoreapp3.1, diverged from local/fast-build"
#>
param(
    [Parameter(Mandatory)][string]$Worktree,
    [Parameter(Mandatory)][string]$Reason,
    [string]$Project = 'BoApi/BoApi/BoApi.csproj',
    [string]$Configuration = 'Debug',
    [string]$LogFile,
    [string]$Root
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'lib/FastBuild.ps1')

$Root = Resolve-WorkspaceRoot $Root
$cfg = Get-ProjectConfig $Root
$wtFull = if ([IO.Path]::IsPathRooted($Worktree)) { [IO.Path]::GetFullPath($Worktree) } else { [IO.Path]::GetFullPath((Join-Path $Root $Worktree)) }
$wtNorm = ($wtFull -replace '\\', '/').TrimEnd('/')
$wtPrefix = (($Root -replace '\\', '/').TrimEnd('/')) + '/' + (($cfg.paths.worktreesDir -replace '\\', '/').Trim('/')) + '/wt-'

if (-not $wtNorm.StartsWith($wtPrefix, [StringComparison]::OrdinalIgnoreCase)) {
    throw "Invoke-HotfixBuild.ps1 only runs on a task worktree under $($cfg.paths.worktreesDir)/wt-<Repo>/ (got: $wtFull)."
}
if (-not (Test-Path -LiteralPath $wtFull -PathType Container)) {
    throw "Worktree directory not found: $wtFull"
}

$branch = ((Invoke-Git -Root $wtFull -GitArgs @('branch', '--show-current')).Lines -join '').Trim()
if (-not $branch) { throw "Cannot determine current branch of $wtFull (detached HEAD?)." }
if ($branch -notmatch '^(hotfix|prelive|release)/') {
    throw "Branch '$branch' is not a hotfix/prelive/release branch. Use Start-FastBuild.ps1 and build in fast-build-<task> instead."
}

$projFull = Join-Path $wtFull ($Project -replace '/', '\')
if (-not (Test-Path -LiteralPath $projFull -PathType Leaf)) {
    throw "Project file not found: $projFull"
}

$tfm = ((Get-Content -LiteralPath $projFull | Select-String '<TargetFramework>.*?</TargetFramework>') | Select-Object -First 1)
$fastBuildTfm = ''
$divergence = '(local/fast-build not present)'
$fbCheck = Invoke-Git -Root $wtFull -GitArgs @('rev-parse', '--verify', '--quiet', 'local/fast-build') -AllowFail
if ($fbCheck.Code -eq 0) {
    $fbProj = (Invoke-Git -Root $wtFull -GitArgs @('show', "local/fast-build:$($Project -replace '\\', '/')") -AllowFail).Lines
    $fastBuildTfm = (($fbProj | Select-String '<TargetFramework>.*?</TargetFramework>') | Select-Object -First 1)
    $div = (Invoke-Git -Root $wtFull -GitArgs @('rev-list', '--left-right', '--count', "local/fast-build...$branch") -AllowFail).Lines -join ''
    if ($div) { $divergence = $div }
}

Write-Host "Hotfix build approved exception:"
Write-Host "  Worktree:       $wtFull"
Write-Host "  Branch:         $branch"
Write-Host "  Branch TFM:     $(if ($tfm) { $tfm.Line.Trim() } else { 'unknown' })"
Write-Host "  fast-build TFM: $(if ($fastBuildTfm) { $fastBuildTfm.Line.Trim() } else { 'unknown' })"
Write-Host "  Divergence:     $divergence (local/fast-build vs $branch)"
Write-Host "  Reason:         $Reason"

$argsList = @('build', '-c', $Configuration, $projFull, '/p:GenerateDocumentationFile=false')
if ($LogFile) {
    $logDir = Split-Path -Parent $LogFile
    if ($logDir) { New-Item -ItemType Directory -Force -Path $logDir | Out-Null }
    & dotnet @argsList *> $LogFile
    $code = $LASTEXITCODE
    "exit=$code" | Add-Content -LiteralPath $LogFile
    Get-Content -LiteralPath $LogFile -Tail 25
    exit $code
}
else {
    & dotnet @argsList
    exit $LASTEXITCODE
}
