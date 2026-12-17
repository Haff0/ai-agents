# Shared helpers for the task automation scripts in ai/tools/ (dot-source this file).
# Paths come from ai/project.json, never hard-coded.

$ErrorActionPreference = 'Stop'
$script:Utf8NoBom = New-Object System.Text.UTF8Encoding($false)
. (Join-Path $PSScriptRoot '../git/lib/GitGateway.ps1')

function Get-RepoRoot {
    param([string]$Root)
    if ($Root) { return (Resolve-Path -LiteralPath $Root).Path.TrimEnd('\', '/') }
    $out = Invoke-GatedGit -GitArgs 'rev-parse', '--show-toplevel' 2>$null
    if ($LASTEXITCODE -ne 0 -or -not $out) { throw 'Not inside a git repository (pass -Root).' }
    return ([string]$out).Trim().Replace('/', [IO.Path]::DirectorySeparatorChar)
}

function Get-ProjectConfig {
    param([Parameter(Mandatory)][string]$Root)
    $file = Join-Path $Root 'ai/project.json'
    if (-not (Test-Path -LiteralPath $file)) { throw "Missing $file" }
    return Get-Content -LiteralPath $file -Raw -Encoding UTF8 | ConvertFrom-Json
}

function Invoke-Git {
    # Runs git in $Root through the git gateway; returns output lines; throws on a non-zero exit unless -AllowFail.
    # A command the gateway refuses always throws.
    param([Parameter(Mandatory)][string]$Root, [Parameter(Mandatory)][string[]]$GitArgs, [switch]$AllowFail)
    $out = Invoke-GatedGit -Root $Root -GitArgs $GitArgs 2>&1
    $code = $LASTEXITCODE
    if ($code -ne 0 -and -not $AllowFail) {
        throw "git $($GitArgs -join ' ') failed ($code): $($out -join ' | ')"
    }
    return [pscustomobject]@{ Code = $code; Lines = @($out | ForEach-Object { "$_" }) }
}

function Invoke-GitFetchCached {
    # Skips `git fetch origin` when FETCH_HEAD was updated within -TtlSeconds (default 300s), unless -Force is set.
    param(
        [Parameter(Mandatory)][string]$Root,
        [int]$TtlSeconds = 300,
        [switch]$Force,
        [switch]$AllowFail
    )
    if (-not $Force -and $TtlSeconds -gt 0) {
        $common = Invoke-Git -Root $Root -GitArgs @('rev-parse', '--path-format=absolute', '--git-common-dir') -AllowFail
        if ($common.Code -eq 0) {
            $commonDir = ($common.Lines -join '').Trim().Replace('/', [IO.Path]::DirectorySeparatorChar)
            $fetchHead = Join-Path $commonDir 'FETCH_HEAD'
            if (Test-Path -LiteralPath $fetchHead -PathType Leaf) {
                $age = ([DateTime]::UtcNow - (Get-Item -LiteralPath $fetchHead).LastWriteTimeUtc).TotalSeconds
                if ($age -ge 0 -and $age -lt $TtlSeconds) {
                    return [pscustomobject]@{ Code = 0; Skipped = $true; AgeSeconds = [int][Math]::Floor($age); Lines = @() }
                }
            }
        }
    }
    $res = Invoke-Git -Root $Root -GitArgs @('fetch', 'origin') -AllowFail:$AllowFail
    return [pscustomobject]@{ Code = $res.Code; Skipped = $false; AgeSeconds = 0; Lines = $res.Lines }
}

function Get-RepoSettings {
    # Per-repo settings (for example devBranch) from the file named by project.json "reposFile"; $null when none.
    param([Parameter(Mandatory)]$Cfg, [Parameter(Mandatory)][string]$Root, [Parameter(Mandatory)][string]$Repo)
    if (-not $Cfg.reposFile) { return $null }
    $file = Join-Path $Root $Cfg.reposFile
    if (-not (Test-Path -LiteralPath $file)) { return $null }
    $all = Get-Content -LiteralPath $file -Raw -Encoding UTF8 | ConvertFrom-Json
    return $all.$Repo
}

function Get-RepoGitRoot {
    # The workspace itself is a repo named by project.json "project"; every name in "repos" lives under paths.reposDir.
    param([Parameter(Mandatory)]$Cfg, [Parameter(Mandatory)][string]$Root, [Parameter(Mandatory)][string]$Repo)
    if ($Repo -eq $Cfg.project) { return $Root }
    if ($Cfg.repos -notcontains $Repo) { throw "Unknown repo '$Repo': not the project and not in ai/project.json repos." }
    return Join-Path $Root (Join-Path $Cfg.paths.reposDir $Repo)
}

function Get-DefaultBase {
    # Base branch for a new task worktree: the repo's devBranch from reposFile, otherwise main.
    param([Parameter(Mandatory)]$Cfg, [Parameter(Mandatory)][string]$Root, [Parameter(Mandatory)][string]$Repo)
    $settings = Get-RepoSettings -Cfg $Cfg -Root $Root -Repo $Repo
    if ($settings -and $settings.devBranch) { return [string]$settings.devBranch }
    return 'main'
}

function Get-LondonStamp {
    # Task logs use Europe/London time, format YYYY-MM-DD HH:mm.
    $tz = try { [TimeZoneInfo]::FindSystemTimeZoneById('GMT Standard Time') } catch { [TimeZoneInfo]::FindSystemTimeZoneById('Europe/London') }
    return [TimeZoneInfo]::ConvertTimeFromUtc([DateTime]::UtcNow, $tz).ToString('yyyy-MM-dd HH:mm')
}

function Read-TextFile {
    param([Parameter(Mandatory)][string]$Path)
    return [IO.File]::ReadAllText($Path, $script:Utf8NoBom)
}

function Write-TextFile {
    # UTF-8 without BOM, keeps whatever line endings the text already has.
    param([Parameter(Mandatory)][string]$Path, [Parameter(Mandatory)][string]$Text)
    [IO.File]::WriteAllText($Path, $Text, $script:Utf8NoBom)
}

function Get-Newline {
    param([string]$Text)
    if ($Text -match "`r`n") { return "`r`n" } else { return "`n" }
}

function Split-TableRow {
    # Cells of a Markdown table row: item 0 is the empty text before the first pipe, the closing pipe is dropped,
    # so item 1 is the first column. "\|" stays inside a cell.
    param([Parameter(Mandatory)][string]$Line)
    return , @(($Line.TrimEnd() -replace '(?<!\\)\|$', '') -split '(?<!\\)\|')
}

function Get-TrackingTable {
    # Separator index and header names of the first table in a tracking README; $null when there is no table.
    param([Parameter(Mandatory)][AllowEmptyString()][string[]]$Lines)
    for ($i = 1; $i -lt $Lines.Count; $i++) {
        if ($Lines[$i] -match '^\|\s*:?-{3,}') {
            $header = @((Split-TableRow $Lines[$i - 1]) | ForEach-Object { $_.Trim() })
            return [pscustomobject]@{ Separator = $i; Header = $header }
        }
    }
    return $null
}

function Get-TaskLocation {
    # Resolves the log directory, README and display id for a plan task, a Jira task or a PR review.
    param([Parameter(Mandatory)]$Cfg, [Parameter(Mandatory)][string]$Root,
          [Parameter(Mandatory)][ValidateSet('plan', 'jira', 'review')][string]$Source,
          [Parameter(Mandatory)][string]$Id, [string]$Repo)
    if ($Source -eq 'plan') {
        $plansDir = Join-Path $Root $Cfg.paths.plansDir
        if ($Id -match '^\d{3}$') {
            $hit = @(Get-ChildItem -LiteralPath $plansDir -Directory -Recurse -Filter "$Id-*" -ErrorAction SilentlyContinue |
                Where-Object { $_.Name -match '^\d{3}-' -and (Test-Path -LiteralPath (Join-Path $_.FullName "$($_.Name).md")) })
            if ($hit.Count -ne 1) { throw "Plan '$Id' matched $($hit.Count) folders under $($Cfg.paths.plansDir); pass the full id." }
            $Id = $hit[0].Name
        }
        $planFile = @(Get-ChildItem -LiteralPath $plansDir -Directory -Recurse -Filter $Id -ErrorAction SilentlyContinue |
            ForEach-Object { Join-Path $_.FullName "$Id.md" } | Where-Object { Test-Path -LiteralPath $_ }) | Select-Object -First 1
        $rootRel = $Cfg.paths.planTasksDir
        $sub = "jt-$($Cfg.project)/$Id"
    } elseif ($Source -eq 'review') {
        # PR numbers repeat across repos, so the display id carries the repo: <Repo>-PR-<n>.
        if (-not $Repo) { throw 'PR reviews need -Repo (pr-<Repo> folder).' }
        if (-not $Cfg.paths.prReviewsDir) { throw 'ai/project.json has no paths.prReviewsDir.' }
        $number = $Id -replace '^(?i).*?pr-?', ''
        if ($number -notmatch '^\d+$') { throw "PR review id must be the PR number, got '$Id'." }
        $planFile = $null
        $rootRel = $Cfg.paths.prReviewsDir
        $sub = "pr-$Repo/$number"
        $Id = "$Repo-PR-$number"
    } else {
        if (-not $Repo) { throw 'Jira tasks need -Repo (jt-<Repo> folder).' }
        $planFile = $null
        $rootRel = $Cfg.paths.jiraTasksDir
        $sub = "jt-$Repo/$Id"
    }
    $taskDir = Join-Path $Root "$rootRel/$sub"
    return [pscustomobject]@{
        Id = $Id; TaskDir = $taskDir; LogFile = Join-Path $taskDir 'log.md'
        ReadmeFile = Join-Path $Root "$rootRel/README.md"; RootRel = $rootRel; SubRel = $sub; PlanFile = $planFile
    }
}
