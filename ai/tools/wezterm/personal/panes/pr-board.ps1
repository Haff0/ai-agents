# Open pull requests with review decision and check state. Needs `gh auth login` once.
param([string]$Repo)
Set-Location $Repo
. "$PSScriptRoot/gh-cache.ps1"
if (-not (Get-Command gh -ErrorAction SilentlyContinue)) { 'gh CLI not installed'; return }
$out = Get-GhCached 'prs' 50 @('pr','list','--state','open','--limit','50','--json','number,title,headRefName,reviewDecision,isDraft,statusCheckRollup')
if ($LASTEXITCODE -ne 0) { 'gh pr list failed: ' + $out.Trim(); return }
$prs = @($out | ConvertFrom-Json | Select-Object -First 15)
if (-not $prs) { 'No open pull requests.'; return }
'{0,-6} {1,-17} {2,-10} {3}' -f 'PR', 'REVIEW', 'CHECKS', 'TITLE'
foreach ($pr in $prs) {
    $ck = @($pr.statusCheckRollup)
    $bad = @($ck | Where-Object { ($_.conclusion -in 'FAILURE', 'TIMED_OUT', 'CANCELLED') -or ($_.state -in 'FAILURE', 'ERROR') }).Count
    $pend = @($ck | Where-Object { (($_.status) -and ($_.status -ne 'COMPLETED')) -or ($_.state -eq 'PENDING') }).Count
    $checks = if (-not $ck.Count) { 'no-checks' } elseif ($bad) { 'failing' } elseif ($pend) { 'pending' } else { 'passing' }
    $review = if ($pr.isDraft) { 'DRAFT' } elseif ($pr.reviewDecision) { $pr.reviewDecision } else { 'REVIEW_REQUIRED' }
    '{0,-6} {1,-17} {2,-10} {3}' -f ('#' + $pr.number), $review, $checks, $pr.title
}

