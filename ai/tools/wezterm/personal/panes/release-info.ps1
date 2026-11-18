# Published GitHub releases and the newest git tags.
param([string]$Repo)
Set-Location $Repo
. "$PSScriptRoot/gh-cache.ps1"
if (Get-Command gh -ErrorAction SilentlyContinue) {
    $out = Get-GhCached 'releases' 110 @('release','list','--limit','6','--json','tagName,name,publishedAt,isLatest,isPrerelease')
    if ($LASTEXITCODE -eq 0) {
        $rel = @($out | ConvertFrom-Json)
        if ($rel) {
            'RELEASES'
            foreach ($r in $rel) { '{0,-18} {1:yyyy-MM-dd}  {2}{3}' -f $r.tagName, $r.publishedAt, $r.name, $(if ($r.isLatest) { '  latest' } elseif ($r.isPrerelease) { '  pre-release' } else { '' }) }
        }
        else { 'RELEASES: none published yet' }
    }
    else { 'RELEASES: gh release list failed' }
}
''
$tags = @(git tag --sort=-creatordate --format='%(refname:short)|%(creatordate:short)' 2>$null | Select-Object -First 6)
if ($tags) { 'TAGS'; foreach ($t in $tags) { $a = $t -split '\|'; '{0,-18} {1}' -f $a[0], $a[1] } } else { 'TAGS: none' }

