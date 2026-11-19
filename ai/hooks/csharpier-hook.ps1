# PostToolUse hook: format a just-edited .cs file with CSharpier. Never blocks the edit.
$ErrorActionPreference = 'Stop'
try {
    $payload = [Console]::In.ReadToEnd() | ConvertFrom-Json
    $path = $payload.tool_input.file_path
    if ($path -and $path -like '*.cs') {
        $root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
        Push-Location $root
        try { dotnet csharpier format "$path" | Out-Null } finally { Pop-Location }
    }
} catch {
    [Console]::Error.WriteLine("csharpier-hook: $($_.Exception.Message)")
}
exit 0
