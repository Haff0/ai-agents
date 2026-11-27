# PostToolUse hook: format the changed lines of a just-edited .cs file with CSharpier. Never blocks the edit.
$ErrorActionPreference = 'Stop'
try {
    $payload = [Console]::In.ReadToEnd() | ConvertFrom-Json
    $path = $payload.tool_input.file_path
    if ($path -and $path -like '*.cs') {
        & (Join-Path (Split-Path -Parent $PSScriptRoot) 'tools/Format-ChangedCSharp.ps1') $path
    }
} catch {
    [Console]::Error.WriteLine("csharpier-hook: $($_.Exception.Message)")
}
exit 0
