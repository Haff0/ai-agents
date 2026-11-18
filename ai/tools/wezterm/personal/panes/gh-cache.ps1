# Shared cache for `gh` calls. Several panes ask GitHub for the same data (open PRs, workflow runs); with this they
# share one call per TTL. Usage: $out = Get-GhCached 'prs' 50 @('pr','list',...)   (sets $LASTEXITCODE like gh does)
function Get-GhCached([string]$Key, [int]$TtlSeconds, [string[]]$GhArgs) {
    $dir = Join-Path $env:LOCALAPPDATA 'AiKit\cache'
    $file = Join-Path $dir ($Key + '.json')
    try {
        if ((Test-Path -LiteralPath $file) -and (((Get-Date) - (Get-Item -LiteralPath $file).LastWriteTime).TotalSeconds -lt $TtlSeconds)) {
            $global:LASTEXITCODE = 0
            return [IO.File]::ReadAllText($file)
        }
    } catch { }
    $out = gh @GhArgs 2>&1
    if ($LASTEXITCODE -eq 0) {
        try {
            [void](New-Item -ItemType Directory -Force -Path $dir)
            $tmp = $file + '.' + $PID
            [IO.File]::WriteAllText($tmp, ($out -join "`n"), [Text.UTF8Encoding]::new($false))
            Move-Item -LiteralPath $tmp -Destination $file -Force
        } catch { }
    }
    return ($out -join "`n")
}
