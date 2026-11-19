<#
.SYNOPSIS
  Sets up an extra account for an AI CLI (claude, codex, gemini) on this machine.

.DESCRIPTION
  Each extra account gets its own config directory (login, history, settings) and a
  PowerShell function (<tool>-<Name>, e.g. claude-work) that points the CLI at it through
  the tool's config-dir environment variable. Functions live in a managed block of
  the current user's PowerShell profile; re-running is idempotent.

  Tool        Env var            Default dir          Extra dir used here
  claude      CLAUDE_CONFIG_DIR  ~\.claude            ~\.claude-<Name>
  codex       CODEX_HOME         ~\.codex             ~\.codex-<Name>
  gemini      GEMINI_CLI_HOME    ~ (uses ~\.gemini)   ~\.gemini-<Name>  (CLI creates .gemini inside)

.EXAMPLE
  pwsh ai/tools/accounts/New-AiAccount.ps1 -Tool claude -Name work
  pwsh ai/tools/accounts/New-AiAccount.ps1 -Tool codex -Name personal -Login
  pwsh ai/tools/accounts/New-AiAccount.ps1 -Tool claude -Name work -Remove
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][ValidateSet('claude', 'codex', 'gemini')][string]$Tool,
    [Parameter(Mandatory)][ValidatePattern('^[A-Za-z0-9_-]+$')][string]$Name,
    [switch]$Login,   # start the tool right away so you can log in
    [switch]$Remove,  # remove the function from the profile (keeps the config dir and its login)
    [string]$ProfilePath = $PROFILE.CurrentUserAllHosts
)

$ErrorActionPreference = 'Stop'
$envVar = @{ claude = 'CLAUDE_CONFIG_DIR'; codex = 'CODEX_HOME'; gemini = 'GEMINI_CLI_HOME' }[$Tool]
$dirName = ".$Tool-$Name"
$funcName = "$Tool-$Name"
$begin = "# >>> ai-account:$funcName >>>"
$end = "# <<< ai-account:$funcName <<<"

if (-not (Get-Command $Tool -ErrorAction SilentlyContinue)) {
    Write-Warning "'$Tool' is not on PATH. The function will be created, but install the CLI before using it."
}

$existing = if (Test-Path $ProfilePath) { Get-Content $ProfilePath -Raw } else { '' }
$pattern = "(?s)\r?\n?" + [regex]::Escape($begin) + ".*?" + [regex]::Escape($end) + "\r?\n?"
$cleaned = [regex]::Replace($existing, $pattern, "`n")

if ($Remove) {
    if ($PSCmdlet.ShouldProcess($ProfilePath, "Remove function $funcName")) {
        Set-Content $ProfilePath $cleaned.TrimEnd() -Encoding UTF8
        Write-Host "Removed '$funcName' from profile. Config dir ~\$dirName was kept."
    }
    return
}

$block = @"
$begin
function $funcName { `$old = `$env:$envVar; `$env:$envVar = "`$HOME\$dirName"; try { $Tool @args } finally { `$env:$envVar = `$old } }
$end
"@

if ($PSCmdlet.ShouldProcess($ProfilePath, "Add function $funcName -> ~\$dirName ($envVar)")) {
    New-Item -ItemType Directory -Force (Split-Path $ProfilePath) | Out-Null
    New-Item -ItemType Directory -Force (Join-Path $HOME $dirName) | Out-Null
    Set-Content $ProfilePath (($cleaned.TrimEnd() + "`n`n" + $block + "`n").TrimStart()) -Encoding UTF8
    Write-Host "Done. Open a new PowerShell and run '$funcName' (config dir: ~\$dirName)."
    if ($Login) {
        $old = [Environment]::GetEnvironmentVariable($envVar)
        [Environment]::SetEnvironmentVariable($envVar, (Join-Path $HOME $dirName))
        try { & $Tool } finally { [Environment]::SetEnvironmentVariable($envVar, $old) }
    }
}
