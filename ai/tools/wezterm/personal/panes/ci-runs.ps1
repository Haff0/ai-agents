# Latest GitHub Actions runs (shared cache). Needs `gh auth login` once.
param([string]$Repo, [string]$Workflow = '')
Set-Location $Repo
. "$PSScriptRoot/gh-cache.ps1"
if (-not (Get-Command gh -ErrorAction SilentlyContinue)) { 'gh CLI not installed'; return }
$ghArgs = @('run', 'list', '--limit', '50', '--json', 'workflowName,conclusion,status,headBranch,createdAt')
$key = 'runs'
if ($Workflow) { $ghArgs += '--workflow', $Workflow; $key = 'runs-' + ($Workflow -replace '[^\w.-]', '_') }
$out = Get-GhCached $key 50 $ghArgs
if ($LASTEXITCODE -ne 0) { 'gh run list failed: ' + $out.Trim(); return }
$runs = @($out | ConvertFrom-Json | Select-Object -First 14)
if (-not $runs) { 'No workflow runs.'; return }
'{0,-12} {1,-11} {2,-16} {3}' -f 'RESULT', 'STARTED', 'WORKFLOW', 'BRANCH'
foreach ($r in $runs) {
    $c = if ($r.status -eq 'completed') { $r.conclusion } else { $r.status }
    $wf = if ($r.workflowName.Length -gt 16) { $r.workflowName.Substring(0, 15) + '~' } else { $r.workflowName }
    '{0,-12} {1:MM-dd HH:mm}  {2,-16} {3}' -f $c, $r.createdAt, $wf, $r.headBranch
}
