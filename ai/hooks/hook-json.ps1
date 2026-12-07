# Shared JSON reader for the guards that run inside the one pre-tool-hook.ps1 process.
# Several guards read the same file (ai/project.json) in one call; the cache keeps one parsed copy per process.
# The key is the full path plus the file's write time and size, so an edited file is always read again (no stale config).
# Callers must treat the returned object as read-only. A missing or broken file throws, as Get-Content/ConvertFrom-Json did.
# Dot-source it from each guard: the guards are loaded into separate modules, so the cache lives in a global variable.
# Keep compatible with Windows PowerShell 5.1.

function Read-HookJson {
    param([Parameter(Mandatory)][string]$Path)
    if (-not $global:HookJsonCache) { $global:HookJsonCache = @{} }
    $file = Get-Item -LiteralPath $Path -ErrorAction Stop
    $stamp = '{0}:{1}' -f $file.LastWriteTimeUtc.Ticks, $file.Length
    $hit = $global:HookJsonCache[$file.FullName]
    if ($hit -and $hit.Stamp -eq $stamp) { return $hit.Value }
    $value = Get-Content -Raw -Encoding UTF8 -LiteralPath $file.FullName | ConvertFrom-Json
    $global:HookJsonCache[$file.FullName] = @{ Stamp = $stamp; Value = $value }
    return $value
}
