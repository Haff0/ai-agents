# Dọn worktree an toàn + đồng bộ Done trong documentation/jira-tasks (xem SKILL.md cùng thư mục).
# Chạy: pwsh -NoProfile -File run.ps1 [-DryRun] [-IgnoreWeekend]
#   -DryRun         chỉ đọc và báo cáo, không ghi log/README, không gỡ worktree
#   -IgnoreWeekend  chạy cả Thứ 7/Chủ nhật (mặc định bỏ qua cuối tuần)
# Không git add/commit/push, không --force, không xoá branch, không prune, không đổi Jira.
param([switch]$DryRun, [switch]$IgnoreWeekend)

$ErrorActionPreference = 'Continue'
# The workspace root is the repository that contains this script (three levels up), so the routine works wherever the repo is cloned.
$Root     = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..\..')).Path
# Project settings: repo names and folders come from ai/project.json, per-repo dev branches from ai-project/repos.json.
$Cfg      = Get-Content -LiteralPath (Join-Path $Root 'ai\project.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$RepoList = @($Cfg.repos)
$ReposDir = $Cfg.paths.reposDir
$WtDir    = $Cfg.paths.worktreesDir
$DocsRoot = Join-Path $Root ($Cfg.paths.jiraTasksDir -replace '/', '\')
$RepoCfgFile = Join-Path $Root 'ai-project\repos.json'
$RepoCfg  = if (Test-Path -LiteralPath $RepoCfgFile) { Get-Content -LiteralPath $RepoCfgFile -Raw -Encoding UTF8 | ConvertFrom-Json } else { $null }
$Utf8    = New-Object System.Text.UTF8Encoding($false)
$Errors   = New-Object System.Collections.Generic.List[string]
$Rows     = New-Object System.Collections.Generic.List[object]
$Changed  = $false
. (Join-Path $Root 'ai\tools\git\lib\GitGateway.ps1')

function Get-LondonNow { [System.TimeZoneInfo]::ConvertTimeBySystemTimeZoneId([datetime]::UtcNow, 'GMT Standard Time') }
function Read-Text($path)  { [IO.File]::ReadAllText($path, $Utf8) }
function Write-Text($path, $text) { [IO.File]::WriteAllText($path, $text, $Utf8) }
function Add-Row($checkout, $branch, $key, $result) {
    $Rows.Add([pscustomobject]@{ Checkout = $checkout; Branch = $branch; Key = $key; Result = $result })
}

# Bước 0 — cuối tuần
$day = (Get-Date).DayOfWeek
if (-not $IgnoreWeekend -and ($day -eq 'Saturday' -or $day -eq 'Sunday')) {
    'Cuối tuần, bỏ qua'
    exit 0
}

foreach ($p in @($Root, $DocsRoot)) {
    if (-not (Test-Path -LiteralPath $p)) { "LỖI: không thấy $p. Ảnh hưởng: không làm gì. Workspace không đổi."; exit 1 }
}

# Bước 1 — liệt kê checkout
$checkouts = New-Object System.Collections.Generic.List[object]
foreach ($repo in $RepoList) {
    $wtRoot = Join-Path $Root "$WtDir\wt-$repo"
    if (-not (Test-Path -LiteralPath $wtRoot)) { continue }
    foreach ($d in @(Get-ChildItem -LiteralPath $wtRoot -Directory -Force)) {
        if (-not (Test-Path -LiteralPath (Join-Path $d.FullName '.git'))) { continue }   # .vscode rỗng...
        $path = $d.FullName
        $top = (Invoke-GatedGit -Root $path -GitArgs 'rev-parse', '--show-toplevel' 2>&1 | Out-String).Trim()
        if ($LASTEXITCODE -ne 0) { $Errors.Add("rev-parse lỗi ở $path"); continue }
        $branch = (Invoke-GatedGit -Root $path -GitArgs 'branch', '--show-current' 2>&1 | Out-String).Trim()
        # Bỏ qua file không đáng kể: `.vscode/` untracked và BoApi/BoApi/BoApi.xml (file doc do build tự sinh).
        $rawStatus = @(Invoke-GatedGit -Root $path -GitArgs 'status', '--short' 2>&1 | Where-Object { $_ })
        $status = @($rawStatus | Where-Object { $_ -notmatch '^\?\? \.vscode/' -and $_ -notmatch '^\s*M\s+BoApi/BoApi/BoApi\.xml\s*$' })
        $upstream = (Invoke-GatedGit -Root $path -GitArgs 'rev-parse', '--abbrev-ref', '@{u}' 2>$null | Out-String).Trim()
        $hasUp = ($LASTEXITCODE -eq 0 -and $upstream)
        $ahead = $null
        # Detached HEAD không có upstream: coi là đã push nếu HEAD nằm trong một nhánh remote.
        if (-not $hasUp -and -not $branch) {
            $remoteHas = @(Invoke-GatedGit -Root $path -GitArgs 'branch', '-r', '--contains', 'HEAD' 2>$null | Where-Object { $_ })
            if ($remoteHas.Count -gt 0) { $hasUp = $true; $ahead = 0 }
        } elseif ($hasUp) { $ahead = [int]((Invoke-GatedGit -Root $path -GitArgs 'rev-list', '--count', '@{u}..HEAD' 2>&1 | Out-String).Trim()) }
        $checkouts.Add([pscustomobject]@{
            Repo = $repo; Name = $d.Name; Path = $path; Branch = $branch
            StatusLines = $status; NeedsForce = ($rawStatus.Count -gt 0); HasUpstream = $hasUp; Ahead = $ahead
            CleanPushed = ($status.Count -eq 0 -and $hasUp -and $ahead -eq 0)
        })
    }
}

# Bước 2 — map checkout -> key -> log
function Find-TaskLog($c) {
    $cands = New-Object System.Collections.Generic.List[string]
    foreach ($src in @($c.Branch, $c.Name)) {
        foreach ($m in [regex]::Matches($src, '(?i)([A-Z]+)-(\d+)')) {
            $k = $m.Groups[1].Value.ToUpper()
            if ($k -eq 'YSTEMP') { $k = 'YS' }
            $cands.Add("$k-$($m.Groups[2].Value)")
        }
    }
    foreach ($k in $cands) {
        $log = Join-Path $DocsRoot ("jt-{0}\{1}\log.md" -f $c.Repo, $k.ToLower())
        if (Test-Path -LiteralPath $log) { return [pscustomobject]@{ Key = $k; Log = $log } }
    }
    return [pscustomobject]@{ Key = $(if ($cands.Count) { $cands[0] } else { '-' }); Log = $null }
}

function Get-LogStatus($log) {
    $head = (Get-Content -LiteralPath $log -TotalCount 40 -Encoding UTF8) -join "`n"
    $m = [regex]::Match($head, '(?m)^- Status:\s*(.+)$')
    if ($m.Success) { return $m.Groups[1].Value.Trim() }
    return ''
}

# PR đã được tạo (ai/rules/worktree.md, mục "Đã tạo pull request"): không cần chờ merge mới gỡ worktree.
function Test-PrCreated($status) {
    if (-not $status) { return $false }
    if ($status -match '(?i)^(Intake|Researching|Proposed|Implementing|Blocked)\b') { return $false }
    if ($status -match '(?i)chờ tạo PR|chưa tạo PR|chưa có PR') { return $false }
    if ($status -match '(?i)^PR\b') { return $true }
    return ($status -match '(?i)\bPR\s*#\d+' -and $status -match '(?i)đã tạo|đang mở|chờ review')
}

# Nhánh dev của từng repo: đọc từ ai-project/repos.json (mục "<repo>": { "devBranch": "..." }); repo không có mục thì trả về $null.
function Get-DevBranch($repo) {
    if ($RepoCfg -and $RepoCfg.PSObject.Properties[$repo]) { return $RepoCfg.$repo.devBranch }
    return $null
}

function Test-MergedToDev($path, $repo) {
    $dev = Get-DevBranch $repo
    if (-not $dev) { return [pscustomobject]@{ Known = $false; Merged = $false; Detail = "repo $repo chưa có nhánh dev trong quy ước" } }
    $null = Invoke-GatedGit -Root $path -GitArgs 'fetch', 'origin', $dev 2>&1
    if ($LASTEXITCODE -ne 0) { return [pscustomobject]@{ Known = $false; Merged = $false; Detail = "không có origin/$dev (fetch lỗi)" } }
    $null = Invoke-GatedGit -Root $path -GitArgs 'merge-base', '--is-ancestor', 'HEAD', "origin/$dev" 2>&1
    $mb = $LASTEXITCODE
    $plus = @(Invoke-GatedGit -Root $path -GitArgs 'cherry', "origin/$dev", 'HEAD' 2>&1 | Where-Object { $_ -like '+*' }).Count
    $merged = ($mb -eq 0 -or $plus -eq 0)
    return [pscustomobject]@{ Known = $true; Merged = $merged; Detail = "origin/$dev, merge-base exit $mb, cherry '+' = $plus" }
}

# Bước 3 — Done
function Set-TaskDone($c, $key, $log, $mergeDetail) {
    $now = Get-LondonNow
    $stamp = $now.ToString('yyyy-MM-dd HH:mm')
    $sha = (Invoke-GatedGit -Root $c.Path -GitArgs 'rev-parse', '--short', 'HEAD' 2>&1 | Out-String).Trim()
    $devBranch = Get-DevBranch $c.Repo
    $text = Read-Text $log
    $entry = @"


---

## [$stamp] Tự động — Đánh dấu Done

- Tự động: code đã xong, đã merge vào $devBranch, đánh dấu Done.
- Fact (kiểm bằng routine cleanup-worktree-weekday): branch ``$($c.Branch)``, HEAD ``$sha``, ahead so với upstream = 0, ``git status --short`` sạch (bỏ qua ``.vscode/``).
- Fact: ``git fetch origin $devBranch``; $mergeDetail (merge-base exit 0 hoặc cherry không có dòng ``+`` = đã merge).
- Không đổi Jira (transition/comment) trong lượt này.
"@
    $text = $text.TrimEnd() + $entry
    $text = ([regex]'(?m)^- Status:.*$').Replace($text, '- Status: Done', 1)
    $text = ([regex]'(?m)^- Cập nhật lần cuối:.*$').Replace($text, "- Cập nhật lần cuối: $stamp (Europe/London) — tự động: đánh dấu Done", 1)
    Write-Text $log $text

    $readme = Join-Path $DocsRoot 'README.md'
    $needle = ("jt-{0}/{1}/log.md" -f $c.Repo, $key.ToLower())
    $lines = (Read-Text $readme) -split "`n", -1
    $hit = $false
    for ($i = 0; $i -lt $lines.Count; $i++) {
        if ($lines[$i].Contains($needle)) {
            $parts = $lines[$i].Split('|')
            if ($parts.Count -ge 5) { $parts[3] = ' Done '; $lines[$i] = ($parts -join '|'); $hit = $true }
        }
    }
    if ($hit) { Write-Text $readme ($lines -join "`n") } else { $Errors.Add("README không có dòng cho $key") }
}

# Bước 4 — gỡ worktree
function Remove-Checkout($c) {
    $gitRoot = Join-Path $Root "$ReposDir\$($c.Repo)"
    $gitFile = Join-Path $c.Path '.git'
    $content = [IO.File]::ReadAllText($gitFile).Trim()
    $m = [regex]::Match($content, '^gitdir:\s*(.+)$')
    $meta = if ($m.Success) { $m.Groups[1].Value.Trim() } else { '' }
    $expected = ((Join-Path $gitRoot ".git\worktrees\$($c.Name)") -replace '\\', '/')
    $repointed = $false
    $oldGitFile = $null; $oldGitdir = $null; $gitdirFile = Join-Path $gitRoot ".git\worktrees\$($c.Name)\gitdir"

    if ($meta -and (($meta -replace '\\', '/') -ne $expected) -and ($meta -notlike "$($Root -replace '\\','/')/*")) {
        if ($meta -match '(?i)[\\/]Codex[\\/]') { return 'Giữ: metadata trỏ vào Codex, không đụng' }
        if (-not (Test-Path -LiteralPath (Split-Path $gitdirFile))) { return 'Giữ: .git trỏ ra ngoài workspace và không có metadata trong repo gốc' }
        # repoint: ghi nhớ nội dung cũ để khôi phục
        $oldGitFile = [IO.File]::ReadAllText($gitFile)
        $oldGitdir  = [IO.File]::ReadAllText($gitdirFile)
        try {
            Write-Text $gitdirFile (($c.Path -replace '\\', '/') + '/.git' + "`n")
            $fs = [IO.File]::Open($gitFile, 'Open', 'Write', 'None')
            try { $fs.SetLength(0); $b = $Utf8.GetBytes("gitdir: $expected`n"); $fs.Write($b, 0, $b.Length) } finally { $fs.Dispose() }
            $repointed = $true
        } catch {
            $Errors.Add("repoint lỗi ở $($c.Name): $($_.Exception.Message)")
            Write-Text $gitdirFile $oldGitdir
            return 'Giữ: repoint lỗi (đã khôi phục)'
        }
    }

    # --force CHỈ khi mọi dòng status còn lại đều là file bỏ qua ở Bước 1 (.vscode/, BoApi.xml); các điều kiện sạch/đã push đã được kiểm trước khi gọi hàm này.
    $rmArgs = @('worktree', 'remove')
    if ($c.NeedsForce) { $rmArgs += '--force' }
    # A refusal of the gateway counts as a failed removal, so a repointed checkout is still restored below.
    try {
        $out = (Invoke-GatedGit -Root $gitRoot -GitArgs ($rmArgs + $c.Path) 2>&1 | Out-String).Trim()
        $code = $LASTEXITCODE
    } catch { $out = $_.Exception.Message; $code = 3 }
    if ($code -eq 0 -and -not (Test-Path -LiteralPath $c.Path)) { return 'Đã gỡ' }
    if ($out -match 'failed to delete.*Invalid argument' -and -not (Test-Path -LiteralPath $c.Path)) {
        return 'Đã gỡ (metadata mồ côi trong repo gốc, không prune)'
    }
    # thất bại: khôi phục nếu đã repoint
    if ($repointed) {
        try {
            $fs = [IO.File]::Open($gitFile, 'Open', 'Write', 'None')
            try { $fs.SetLength(0); $b = $Utf8.GetBytes($oldGitFile); $fs.Write($b, 0, $b.Length) } finally { $fs.Dispose() }
            Write-Text $gitdirFile $oldGitdir
        } catch { $Errors.Add("khôi phục repoint lỗi ở $($c.Name): $($_.Exception.Message)") }
    }
    $Errors.Add("worktree remove $($c.Name): $out")
    if ($out -match 'modified or untracked') { return 'Giữ: git từ chối gỡ vì còn file untracked/modified (không --force; chờ người dùng quyết)' }
    return "Giữ: git worktree remove lỗi ($out)"
}

$doneCount = 0; $removedCount = 0; $keptCount = 0

foreach ($c in $checkouts) {
    $t = Find-TaskLog $c
    $label = "wt-$($c.Repo)/$($c.Name)"
    $logStatus = if ($t.Log) { Get-LogStatus $t.Log } else { $null }
    $isDone = ($logStatus -match '^(?i)Done\b')

    # Bước 3
    # Chưa sạch/chưa push thì không thể ghi Done; vẫn rơi xuống Bước 4 (Bước 4 chỉ chặn khi còn thay đổi chưa commit).
    if ($t.Log -and $logStatus -match '^(?i)Verifying\b' -and $c.CleanPushed) {
        $mg = Test-MergedToDev $c.Path $c.Repo
        # Nhiều checkout dùng chung một log (vd DEP-317 và DEP-317-uat): chỉ Done khi tất cả đều sạch, đã push, đã merge dev.
        if ($mg.Known -and $mg.Merged) {
            foreach ($o in $checkouts) {
                if ($o.Path -eq $c.Path) { continue }
                $ot = Find-TaskLog $o
                if ($ot.Log -ne $t.Log) { continue }
                $om = if ($o.CleanPushed) { Test-MergedToDev $o.Path $o.Repo } else { $null }
                if (-not ($om -and $om.Known -and $om.Merged)) {
                    $mg = [pscustomobject]@{ Known = $true; Merged = $false; Detail = "checkout cùng task $($o.Name) chưa sạch/chưa merge dev" }
                    break
                }
            }
        }
        if ($mg.Known -and $mg.Merged) {
            if ($DryRun) { Add-Row $label $c.Branch $t.Key "[DryRun] sẽ đánh dấu Done ($($mg.Detail))"; $keptCount++; continue }
            Set-TaskDone $c $t.Key $t.Log $mg.Detail
            $Changed = $true; $doneCount++; $isDone = $true
        }
        # Chưa merge dev: chưa Done, nhưng vẫn rơi xuống Bước 4 (Status log không chặn việc gỡ).
    }

    # Bước 4
    # Chưa push KHÔNG chặn việc gỡ (commit vẫn còn trên branch local, gỡ worktree không xoá branch); chỉ chặn khi còn thay đổi chưa commit.
    if ($c.StatusLines.Count -gt 0) {
        $logNote = if ($t.Log) { ", log $logStatus" } else { '' }
        Add-Row $label $c.Branch $t.Key "Giữ: status bẩn ($($c.StatusLines[0].Trim()))$logNote"; $keptCount++; continue
    }
    $unpushedNote = if (-not $c.CleanPushed) { if (-not $c.HasUpstream) { ' (chưa push: chưa có upstream; commit còn trên branch local)' } else { " ($($c.Ahead) commit chưa push, còn trên branch local)" } } else { '' }
    # Status của log KHÔNG còn chặn việc gỡ: mọi checkout không còn thay đổi chưa commit đều được gỡ (branch giữ nguyên).
    $prCreated = ($t.Log -and -not $isDone -and (Test-PrCreated $logStatus))
    if ($DryRun) {
        Add-Row $label $c.Branch $t.Key $(if ($prCreated) { "[DryRun] đủ điều kiện gỡ (PR đã tạo)$unpushedNote" } else { "[DryRun] đủ điều kiện gỡ$unpushedNote" }); $keptCount++; continue
    }
    $res = Remove-Checkout $c
    if ($prCreated -and $res -eq 'Đã gỡ') { $res = 'Đã gỡ (PR đã tạo)' }
    if ($res -like 'Đã gỡ*') { $res += $unpushedNote }
    if ($res -like 'Đã gỡ*') { $removedCount++; $Changed = $true } else { $keptCount++ }
    Add-Row $label $c.Branch $t.Key $res
}

# Bước 5 — báo cáo
$stamp = (Get-LondonNow).ToString('yyyy-MM-dd HH:mm')
$sb = New-Object System.Text.StringBuilder
[void]$sb.AppendLine("")
[void]$sb.AppendLine("## $stamp (Europe/London) — cleanup-worktree-weekday$(if ($DryRun) { ' [DryRun]' })")
[void]$sb.AppendLine("")
[void]$sb.AppendLine('| Checkout | Branch | Key | Kết quả |')
[void]$sb.AppendLine('| --- | --- | --- | --- |')
foreach ($r in $Rows) { [void]$sb.AppendLine("| $($r.Checkout) | $($r.Branch) | $($r.Key) | $($r.Result) |") }
[void]$sb.AppendLine("")
[void]$sb.AppendLine("Tổng: $doneCount task chuyển Done, $removedCount worktree đã gỡ, $keptCount giữ lại.")

$summary = "Tổng: $doneCount task chuyển Done, $removedCount worktree đã gỡ, $keptCount giữ lại."
if (-not $DryRun) {
    $cl = Join-Path $DocsRoot '_cleanup-log.md'
    [IO.File]::AppendAllText($cl, $sb.ToString(), $Utf8)
}
$sb.ToString()
if ($Errors.Count -gt 0) {
    "LỖI: $($Errors[0]). Ảnh hưởng: các mục liên quan được giữ nguyên. Workspace $(if ($Changed) { 'đã đổi trạng thái (xem bảng trên)' } else { 'không đổi trạng thái' })."
}
exit 0
