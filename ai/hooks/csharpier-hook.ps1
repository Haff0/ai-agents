# PostToolUse hook: format a just-edited .cs file with CSharpier. Never blocks the edit.
$ErrorActionPreference = 'Stop'
try {
    $payload = [Console]::In.ReadToEnd() | ConvertFrom-Json
    $path = $payload.tool_input.file_path
    if ($path -and $path -like '*.cs') {
        $root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
        $targetPath = if ([System.IO.Path]::IsPathRooted($path)) {
            $path
        } elseif ($payload.cwd) {
            Join-Path $payload.cwd $path
        } else {
            Join-Path $root $path
        }
        Push-Location $root
        try {
            $out = dotnet csharpier format "$targetPath" 2>&1 | Out-String
            if ($LASTEXITCODE -ne 0) { [Console]::Error.WriteLine("csharpier-hook: format failed for '$targetPath' (exit $LASTEXITCODE): $($out.Trim())") }
        } finally { Pop-Location }
    }
} catch {
    [Console]::Error.WriteLine("csharpier-hook: $($_.Exception.Message)")
}
exit 0
