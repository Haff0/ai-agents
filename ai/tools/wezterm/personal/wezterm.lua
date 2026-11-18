local wezterm = require 'wezterm'
local act = wezterm.action
local config = wezterm.config_builder()

----------------------------------------------------------------------------------------------------
-- Settings you are likely to edit
----------------------------------------------------------------------------------------------------
-- Set AI_KIT_REPO (Install-WezTermSetup.ps1 does) or keep the repo at ~/source/repos/Haff0/AI-Tool-Management.
local repo = os.getenv('AI_KIT_REPO') or os.getenv('AI_TOOL_REPO') or ((os.getenv('USERPROFILE') or '.'):gsub('\\', '/') .. '/source/repos/Haff0/AI-Tool-Management')
local wez_scripts = repo .. '/ai/tools/wezterm'
local ai_shell_title = 'AI-SHELL' -- session.ps1 finds the pane by this tab title: do not rename.
local default_workspace = 'review' -- used when no previous workspace was saved
-- Lazy loading. Every pane runs a long-lived process (claude, polling scripts, shells), so building everything at start
-- costs memory, CPU and a burst of processes.
--   lazy_workspaces: only the workspace you start in is built; each other one is built the first time you switch to it
--                    (Alt+N). Workspaces in background_workspaces are still built a few seconds after start.
--   lazy_tabs:       only the first tab of a workspace is built; the other tabs are cheap placeholders that turn into the
--                    real panes the first time you open them. A tab with eager = true in `layouts` is always built.
-- Set either to false to build everything up front (workspaces one second apart, as before).
local lazy_workspaces = true
local lazy_tabs = true
-- snapshots: a tab that is not live yet shows the last content of its panes (taken by the polling scripts every cycle,
-- and by WezTerm when you leave a workspace or quit with Ctrl+Alt+Q) instead of an empty "Starting ..." line.
-- lazy_dwell_ticks: how long you must stay on a snapshot tab before it goes live (status ticks of 0.3 s). Flying
-- through tabs with the keyboard starts nothing; stop on one and it starts after about 1 s.
local snapshots = true
local lazy_dwell_ticks = 3
-- sleep_minutes: a tab you have not looked at for this long stops refreshing (its polling panes pause: no git, gh or
-- docker calls). Looking at it again resumes them at once. 0 turns this off. Home is never put to sleep.
local sleep_minutes = 15
-- Kept running even when lazy: Home hosts the digest that feeds the "!N" markers on the workspace strip.
local background_workspaces = {'dash'}
-- Whole-word matches (prod, production). A cwd or pane title containing one turns the right status red,
-- so `product` / `reproduce` do not trigger it but `compose.prod.yml` or an ssh title `deploy@prod-1` does.
local prod_patterns = {'prod', 'production'}

-- API base URLs the Ops "Health" tab probes (/health/ready and /health/live), for example staging or production:
--   local ops_health_urls = {'https://staging.example.com', 'https://api.example.com'}
-- The local compose API is detected automatically when its container is running. Leave empty if you have none.
local ops_health_urls = {}

-- Docker compose file the Ops workspace follows (repo has docker-compose.yml, deploy/docker-compose.staging.yml, deploy/docker-compose.prod.yml).
local compose_file = repo .. '/docker-compose.yml'
-- Follows logs of every service in the compose file. Waits quietly while the stack is down, so it also works before `docker compose up`.
local ops_log_cmd = (
    "while ($true) { if (docker compose -f '%s' ps -q 2>$null) { docker compose -f '%s' logs -f --tail 100 } " ..
        "else { Write-Host 'Waiting for the compose stack (docker compose up)...' -ForegroundColor DarkGray }; Start-Sleep 3 }"
):format(compose_file, compose_file)

-- Remembers the last workspace so the next start opens where you left off.
local state_dir = (os.getenv('LOCALAPPDATA') or '.') .. '/AiKit'
local last_workspace_file = state_dir .. '/wezterm-last-workspace.txt'

----------------------------------------------------------------------------------------------------
-- Appearance
----------------------------------------------------------------------------------------------------
config.default_prog = {'pwsh.exe', '-NoLogo'}
config.color_scheme = 'Catppuccin Mocha'
config.font = wezterm.font 'JetBrains Mono'
config.font_size = 11.0
config.window_background_opacity = 0.95
config.window_decorations = 'RESIZE' -- no title bar and no minimize / maximize / close buttons; the window edge still resizes
config.window_padding = {left = 8, right = 8, top = 6, bottom = 6}
config.scrollback_lines = 20000
config.inactive_pane_hsb = {saturation = 0.8, brightness = 0.55} -- the pane you are in stays bright, the rest dims
config.colors = {
    split = '#cba6f7', -- divider between panes
    cursor_bg = '#f5e0dc',
    cursor_border = '#f5e0dc',
}
config.default_cursor_style = 'BlinkingBar'
config.cursor_blink_rate = 600
config.use_fancy_tab_bar = false
config.tab_max_width = 26
config.hide_tab_bar_if_only_one_tab = false
config.tab_bar_at_bottom = false
config.status_update_interval = 300 -- also how fast focus bounces back off a view-only pane
-- Each workspace is its own window, and every pane runs a long-lived process, so closing used to prompt per window.
-- The watch panes and plain shells are not worth a prompt; claude still asks (it may hold an unsaved session).
-- Quitting or closing a window never asks "Really kill N panes?" (claude sessions are saved on disk by Claude Code).
config.window_close_confirmation = 'NeverPrompt'
config.skip_close_confirmation_for_processes_named = {
    'pwsh.exe', 'powershell.exe', 'cmd.exe', 'docker.exe', 'git.exe', 'wslhost.exe', 'conhost.exe', 'OpenConsole.exe',
}

local colors = {
    base = '#1e1e2e',
    surface = '#313244',
    text = '#cdd6f4',
    subtle = '#6c7086',
    red = '#f38ba8',
}

-- One color per workspace (role). Used for the left status and the active tab.
local workspaces = {
    dash = {label = 'HOME', color = '#f5c2e7'}, -- pink
    review = {label = 'REVIEW', color = '#cba6f7'}, -- mauve
    manage = {label = 'MANAGE', color = '#89b4fa'}, -- blue
    ba = {label = 'BA', color = '#f9e2af'}, -- yellow
    ops = {label = 'OPS', color = '#a6e3a1'}, -- green
}
local workspace_order = {'dash', 'review', 'manage', 'ba', 'ops'}
local workspace_keys = {dash = '1', review = '2', manage = '3', ba = '4', ops = '5'} -- Alt+<key>

----------------------------------------------------------------------------------------------------
-- Pane command helpers
----------------------------------------------------------------------------------------------------
local function ps(command)
    return {'pwsh.exe', '-NoLogo', '-NoExit', '-Command', command}
end

-- Re-runs a command every `secs` seconds, like Unix `watch`. Output is formatted for the pane width and cut to the
-- pane height (leading blank lines dropped); the last line shows when it last refreshed so a hung pane is obvious.
--
-- Lines are colored with ANSI after truncation. Rules are {regex, SGR code}, applied in order (case-insensitive), so
-- put a rule that depends on the start of the line before rules that change it. Status words (green / yellow / red)
-- and dates (gray) apply to every pane unless `no_common` is set (git log would color commit messages).
local common_rules = {
    {'\\b(blocked|error|errors|failed|failure|fatal|exited|unhealthy|dead)\\b', '1;31'},
    {'\\b(warned|warning|pending|restarting|waiting|paused)\\b', '1;33'},
    {'\\b(allowed|success|passed|healthy|running|up)\\b', '1;32'},
    {'\\b\\d{4}-\\d{2}-\\d{2}([T ]\\d{2}:\\d{2}(:\\d{2})?)?', '90'},
    {'✓', '1;32'},
    {'✗|×', '1;31'},
}

-- One-line note shown at the top of a pane (cyan italic) saying what it displays. A watch pane draws it inside its frame;
-- any other pane prints it once before its command. Both mutate and return the args table from ps() / watch().
local function noted(text, args)
    args[5] = ("$note = '%s'; "):format((text:gsub("'", "''"))) .. args[5]
    return args
end

local function banner(text, args)
    -- role=view (base64 'view'): view-only pane that is not a polling watch pane (logs followed live).
    args[5] = ("[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false); [Console]::Write(\"$([char]27)]1337;SetUserVar=role=dmlldw==$([char]27)\\\"); Write-Host ([string][char]0x258E + ' %s') -ForegroundColor DarkCyan; "):format((text:gsub("'", "''"))) .. args[5]
    return args
end

local function watch(command, secs, extra_rules, no_common)
    secs = secs or 5
    local all = {}
    for _, r in ipairs(extra_rules or {}) do
        table.insert(all, r)
    end
    if not no_common then
        for _, r in ipairs(common_rules) do
            table.insert(all, r)
        end
    end
    local rules = {}
    for _, r in ipairs(all) do
        table.insert(rules, ("@('%s','%s')"):format(r[1]:gsub("'", "''"), r[2]))
    end
    -- The pane user var role=watch (OSC 1337 SetUserVar, base64 'watch') marks view-only panes. Window titles do NOT reach
    -- WezTerm through ConPTY on this setup (tested: pane:get_title() stays 'pwsh.exe'), user vars do.
    -- The tab bar uses the mark to ignore unseen output (they redraw every cycle), and focus bounces off them.
    -- UTF-8 output: the console code page of a new pane is the OEM one, which turns Vietnamese letters into '?'.
    return ps(([=[[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
$e = [char]27; [Console]::Write("$e]1337;SetUserVar=role=d2F0Y2g=$e\")
$rules = @(%s)
# No flicker: the command runs first, then one frame is written over the old one (cursor home, erase to end of each
# line, erase below). The screen is only cleared when the pane is resized.
# A new pane is first created at a default size and only then resized to its real one (workspaces are built before
# their window is maximized), so the first frame used to be drawn for the wrong size and cut off. Wait for the size
# to settle, and redraw as soon as the pane size changes instead of at the next interval.
Start-Sleep -Milliseconds 1500
if ($env:AIKIT_PANE_KEY) { try { [void](New-Item -ItemType Directory -Force -Path (Join-Path $env:LOCALAPPDATA 'AiKit\snapshots')) } catch { } }
[Console]::Write("$e[2J$e[H$e[?25l"); $size = ''
# Sleep: WezTerm creates AiKit\sleep\<pane key> when this tab has not been looked at for a while and deletes it when
# you come back. While it exists the loop does nothing (no git / gh / docker calls); it refreshes right after it goes.
$sleepf = if ($env:AIKIT_PANE_KEY) { Join-Path $env:LOCALAPPDATA ('AiKit\sleep\' + $env:AIKIT_PANE_KEY) } else { $null }
try { while ($true) {
  if ($sleepf) { while (Test-Path -LiteralPath $sleepf) { Start-Sleep -Milliseconds 500 } }
  $w = $Host.UI.RawUI.WindowSize.Width; $h = $Host.UI.RawUI.WindowSize.Height
  $lines = @(& { %s } 2>&1 | Out-String -Width ($w - 1) -Stream | Where-Object { $_.Trim() -ne '' } | Select-Object -First ($h - 3 - [int][bool]$note))
  $sb = [System.Text.StringBuilder]::new()
  $snap = [System.Text.StringBuilder]::new() # same content without cursor codes: the pane snapshot
  if ($size -ne "$w x $h") { $size = "$w x $h"; [void]$sb.Append("$e[2J") }
  [void]$sb.Append("$e[H")
  if ($note) {
    $n = [string][char]0x258E + ' ' + $note
    if ($n.Length -ge $w) { $n = $n.Substring(0, $w - 2) + '>' }
    [void]$sb.Append("$e[3;36m$n$e[0m$e[K`r`n")
    [void]$snap.Append("$e[3;36m$n$e[0m`r`n")
  }
  foreach ($l in $lines) {
    if ($l.Length -ge $w) { $l = $l.Substring(0, $w - 2) + '>' }
    foreach ($r in $rules) {
      $code = $r[1]
      $l = [regex]::Replace($l, $r[0], [System.Text.RegularExpressions.MatchEvaluator]{ param($m) "$e[${code}m$($m.Value)$e[0m" }, 'IgnoreCase')
    }
    [void]$sb.Append($l).Append("$e[K`r`n")
    [void]$snap.Append($l).Append("`r`n")
  }
  [void]$sb.Append("$e[90m-- " + (Get-Date -Format HH:mm:ss) + " (every %ds)$e[0m$e[K`r`n$e[J")
  [Console]::Write($sb.ToString())
  # First frame is on screen: tells WezTerm this tab is ready to replace its snapshot (user var ready=1, base64 'MQ==').
  if (-not $ready) { $ready = $true; [Console]::Write("$e]1337;SetUserVar=ready=MQ==$e\") }
  # Snapshot for the next start: the tab shows this until it goes live. AIKIT_PANE_KEY is set by the layout builder.
  if ($env:AIKIT_PANE_KEY) {
    try {
      $sf = Join-Path $env:LOCALAPPDATA ('AiKit\snapshots\' + $env:AIKIT_PANE_KEY + '.txt')
      [IO.File]::WriteAllText($sf, "$e[90m-- snapshot " + (Get-Date -Format 'MM-dd HH:mm') + " (not live) --$e[0m`r`n" + $snap.ToString(), [System.Text.UTF8Encoding]::new($false))
    }
    catch { }
  }
  $until = (Get-Date).AddSeconds(%d)
  while ((Get-Date) -lt $until) {
    Start-Sleep -Milliseconds 400
    if ($Host.UI.RawUI.WindowSize.Width -ne $w -or $Host.UI.RawUI.WindowSize.Height -ne $h) { break }
  }
} } finally { [Console]::Write("$e[?25h"); Write-Host 'watch stopped. Alt+X closes this pane, Alt+Shift+R rebuilds the workspace.' -ForegroundColor DarkGray }]=]):format(
        table.concat(rules, ','), command, secs, secs))
end

local claude_routed = ps("$env:AI_SHELL_ROUTE='1'; claude") -- Bash/PowerShell commands go through AI-SHELL
local claude_plain = ps('claude') -- manage / ba panes are not routed through AI-SHELL on purpose
local shell = {'pwsh.exe', '-NoLogo'}
-- Production shell: red prompt, and the pane user var role=prod (base64 'prod') turns the right status red too.
local prod_shell = ps([[$e = [char]27; [Console]::Write("$e]1337;SetUserVar=role=cHJvZA==$e\")
function prompt { Write-Host ('PROD ' + (Get-Location) + '>') -NoNewline -ForegroundColor Red; ' ' }
Write-Host 'PRODUCTION shell: check the target before every command.' -ForegroundColor Red]])

-- sha yellow, refs (HEAD, branches, tags) cyan, graph magenta; commit messages stay plain.
local git_log = watch(("git -C '%s' log --graph --decorate --oneline --all -25"):format(repo), 10, {
    {'(?<=^[*|\\\\/ _]*)[0-9a-f]{7,}', '33'},
    {'\\([^)]*\\)', '1;36'},
    {'^[*|\\\\/ _]+', '1;35'},
}, true)
-- Pane scripts live outside the repo (personal, like this file): %LOCALAPPDATA%/AiKit/panes/<name>.ps1 -Repo <repo>.
-- Each prints plain lines; watch() adds the colors below. They are slow-ish (git per worktree, gh over the network),
-- so their intervals are longer.
local pane_dir = (os.getenv('LOCALAPPDATA') or '.') .. '/AiKit/panes'
local function pane_script(name, extra)
    return ("& '%s/%s.ps1' -Repo '%s' %s"):format(pane_dir, name, repo, extra or '')
end

-- Review queue: branches ahead of main or with uncommitted changes (AI works in worktrees, not the repo root).
local review_queue = watch(pane_script('review-queue'), 20, {
    {'^\\d+ branch\\(es\\) to review', '1;33'},
    {'^Nothing to review.*$', '1;32'},
    {'^\\(\\d+ old worktree.*$', '90'},
    {'^BRANCH.*$', '90'},
    {'^(?!BRANCH|\\d+ branch)\\S+', '1;37'}, -- branch
    {'(?<=^\\S+\\s+)\\+[1-9]\\d*', '1;32'}, -- ahead: has commits to review
    {'(?<=^\\S+\\s+)\\+0(?=\\s)', '90'},
    {'(?<=^\\S+\\s+\\+\\d+\\s+)-\\d+', '90'}, -- behind main
    {'[1-9]\\d* dirty', '1;33'},
    {'\\b0 dirty', '90'},
    {'\\d+ files', '36'},
    {'(?<=files\\s+)\\+\\d+', '1;32'}, -- lines added
    {'(?<=files\\s+\\+\\d+\\s+)-\\d+', '1;31'}, -- lines removed
    {'\\blarge\\b', '1;31'},
    {'\\d+ (minute|hour|day|week|month|year)s? ago', '36'},
})
-- Latest GitHub Actions runs.
local ci_runs = watch(pane_script('ci-runs'), 60, {
    {'^RESULT.*$', '90'},
    {'\\b(skipped|cancelled)\\b', '90'},
    {'\\b(in_progress|queued)\\b', '1;33'},
})
-- Open pull requests: review decision and checks.
local pr_board = watch(pane_script('pr-board'), 60, {
    {'^PR .*$', '90'},
    {'^#\\d+', '1;93'},
    {'\\bAPPROVED\\b', '1;32'},
    {'\\bCHANGES_REQUESTED\\b', '1;31'},
    {'\\b(REVIEW_REQUIRED|DRAFT)\\b', '1;33'},
    {'\\b(failing)\\b', '1;31'},
    {'\\b(passing)\\b', '1;32'},
    {'\\bno-checks\\b', '90'},
})
-- One-screen digest for the Dashboard.
local dash_summary = watch(pane_script('dash-summary'), 45, {
    {'^Needs attention:', '1;31'},
    {'^  ! .*$', '1;33'},
    {'^All clear.*$', '1;32'},
    {'^(REVIEW|GIT|PLANS|CI|PRS|AUDIT|DOCKER|IIS)(?= )', '1;36'}, -- row label (after the rules above: they match from the line start)
    {'\\bsuccess\\b', '1;32'},
    {'\\bfailure\\b', '1;31'},
    {'\\bskipped\\b', '90'},
})
local audit_log = watch(('& "%s/Show-AiShellLog.ps1"'):format(wez_scripts), 15)
-- Docker Desktop off makes `docker ps` hang, so check the engine first.
local docker_ps = watch(pane_script('containers'), 8, {
    {'^NAME.*$', '90'},
    {'^(?!NAME)\\S+', '1;37'}, -- container name
    {'\\bExited\\b', '90'},
    {'\\b(unhealthy|Restarting)\\b', '1;31'},
    {'\\bUp\\b', '1;32'},
    {'\\b(?:[89]\\d|\\d{3,})\\.\\d+%', '1;31'}, -- CPU or memory at 80% or more
})
-- Plan progress (Manage): counts per progress group, open plans by status, plans waiting for real-run acceptance.
local plan_board = watch(pane_script('plan-board'), 60, {
    {'^PLANS.*$', '1;37'},
    {'^(OPEN PLANS|DONE, NOT VERIFIED).*$', '1;36'},
    {'^\\d{3}-\\S+', '1;93'}, -- plan number and name: bold bright yellow
    {'(?<=\\s)in-progress(?=\\s)', '1;33'},
    {'(?<=\\s)approved(?=\\s)', '1;36'},
    {'(?<=\\s)draft(?=\\s)', '90'},
    {'(?<=\\s)abandoned(?=\\s)', '90'},
})
-- One row per open plan: status, last log date, PR + checks, and whether its dependencies are done ("ready").
local plan_pipeline = watch(pane_script('plan-pipeline'), 60, {
    {'^PLAN .*$', '90'},
    {'^\\d{3}-\\S+', '1;93'},
    {'(?<=\\s)in-progress(?=\\s)', '1;33'},
    {'(?<=\\s)approved(?=\\s)', '1;36'},
    {'(?<=\\s)draft(?=\\s)', '90'},
    {'(?<=\\s)abandoned(?=\\s)', '90'},
    {'\\bready\\b', '1;32'},
    {'\\bstarted\\b', '36'},
    {'\\bwaits [\\d,]+', '33'},
    {'#\\d+ (passing)', '1;32'},
    {'#\\d+ failing', '1;31'},
    {'#\\d+ pending', '1;33'},
    {'(?<=\\s)yes(?=\\s)', '1;32'},
})
-- Claude sessions seen today, from the audit log (working / idle / quiet).
local agents = watch(pane_script('agents'), 15, {
    {'^STATE.*$', '90'},
    {'^waiting.*$', '1;33'}, -- Claude is waiting for you: whole line in bold yellow
    {'^working', '1;32'},
    {'^idle', '36'},
    {'^quiet', '90'},
    {'^No Claude.*$', '90'},
})
-- AI cost forecast and open alerts from the API; needs HRM_API_URL / HRM_API_KEY / HRM_PROJECT_ID user env vars.
local cost_forecast = watch(pane_script('cost'), 60, {
    {'^(FORECAST|OPEN ALERTS).*$', '1;36'},
    {'^Not configured.*$', '1;33'},
    {'\\b(critical)\\b', '1;31'},
    {'\\b(warning)\\b', '1;33'},
})
-- Which plans had task-log entries lately (latest "### date" heading of each log.md).
local task_activity = watch(pane_script('task-activity'), 60, {
    {'^today', '1;32'},
    {'^this week', '36'},
    {'^older', '90'},
    {'(?<=^\\S+(?: week)?\\s+\\d\\d-\\d\\d\\s+)\\d{3}-\\S+', '1;93'},
})
-- BA: plans without a customer overview, and open TODO/TBD items in recent docs.
local docs_health = watch(pane_script('docs-health'), 60, {
    {'^(Customer overviews|Open plans without|All open plans|Open items|No TODO).*$', '1;37'},
    {'^  - .*$', '1;33'},
    {'^  \\.\\.\\..*$', '90'},
    {'^\\S+\\.md:\\d+', '1;35'},
})
-- Ops: the release workflow runs.
local release_runs = watch(pane_script('ci-runs', '-Workflow release.yml'), 60, {
    {'^RESULT.*$', '90'},
    {'\\b(skipped|cancelled)\\b', '90'},
    {'\\b(in_progress|queued)\\b', '1;33'},
})
-- Published releases and newest tags.
local release_info = watch(pane_script('release-info'), 120, {
    {'^(RELEASES|TAGS)', '1;36'},
    {'\\blatest\\b', '1;32'},
    {'\\bnone published yet|none\\b', '90'},
    {'^\\S+(?=\\s+\\d{4}-\\d{2}-\\d{2})', '1;93'},
})
-- Service health: API /health/ready and /health/live, and Docker's own health state.
local health_urls = table.concat(ops_health_urls, ',')
-- IIS on this machine: services, sites and app pools (elevated terminal only), worker processes, HTTP probe.
local iis = watch(pane_script('iis'), 15, {
    {'^(SERVICES|SITES|APP POOLS|WORKER PROCESSES|PROBE|LOG TODAY)', '1;36'},
    {'^(Sites and app pools are hidden|Run WezTerm as administrator).*$', '1;33'},
    {'\\b(stopped|stopping|down)\\b', '1;31'},
    {'\\bStarted\\b', '1;32'},
    {'\\bStopped\\b', '1;31'},
    {'error \\(HTTP \\d+\\)|[1-9]\\d* server errors', '1;31'},
    {'\\bHTTP [34]\\d\\d\\b', '1;33'},
    {'^  w3wp \\d+', '1;37'},
})
-- IIS traffic from performance counters (no administrator needed): sites, app pool workers, ASP.NET apps, HTTP.sys queues.
local iis_traffic = watch(pane_script('iis-traffic'), 10, {
    {'^(SITES|APP POOL WORKERS|ASP\\.NET APPLICATIONS|HTTP\\.SYS QUEUES|TCP 80/443)', '1;36'},
    {'^  (SITE|POOL|APPLICATION|QUEUE)\\b.*$', '90'},
    {'^  all sites', '1;37'},
    {'(?<=^  \\S+(?: \\(\\d+\\))?\\s+)[1-9]\\d*(?=\\s+\\d+\\.\\d)', '1;33'}, -- connections / requests in flight
})
-- IIS warnings and errors from the Windows event logs.
local iis_events = watch(pane_script('iis-events'), 30, {
    {'^TIME.*$', '90'},
    {'\\bError\\b', '1;31'},
    {'\\bWarning\\b', '1;33'},
    {'\\bCritical\\b', '1;31'},
    {'^No IIS warnings.*$', '1;32'},
})
local service_health = watch(pane_script('health', ("-Urls '%s'"):format(health_urls)), 15, {
    {'^CONTAINERS.*$', '1;37'},
    {'^  ! .*$', '1;33'},
    {'^No API URL.*$', '90'},
    {'\\bdown\\b', '1;31'},
    {'/health/(ready|live)', '1;36'},
})
-- Path is relative to documentation/ ("\\documentation\\" is 15 characters after the repo path).
local recent_docs = watch(
    ("Get-ChildItem '%s/documentation' -Recurse -Filter *.md | Sort-Object LastWriteTime -Descending | Select-Object -First 25 | ForEach-Object { '{0:MM-dd HH:mm}  {1}' -f $_.LastWriteTime, $_.FullName.Substring(%d) }"):format(
        repo, #repo + 15),
    15, {
        {'(?<=^\\S+ \\S+\\s+)[^\\\\/\\s]+(?=[\\\\/])', '1;35'}, -- top folder
        {'^\\d{2}-\\d{2} \\d{2}:\\d{2}', '90'}, -- date
    })

-- What each view-only pane shows (first line of the pane). Claude and plain shell panes have no note.
noted('Lịch sử commit mọi nhánh. Vàng = sha, cyan = nhánh/tag', git_log)
noted('Hàng đợi review: nhánh có commit mới hoặc thay đổi chưa commit; số file và dòng thêm/bớt so với main. +trước main, -sau main', review_queue)
noted('Các lần chạy CI (GitHub Actions) gần nhất', ci_runs)
noted('PR đang mở: trạng thái review và kết quả checks', pr_board)
noted('Việc cần bạn xử lý ngay (review, CI, PR, audit, Docker)', dash_summary)
noted('Bảng đầy đủ lệnh AI hôm nay (cho phép / cảnh báo / chặn)', audit_log)
noted('Container Docker: trạng thái, CPU/RAM (đỏ = từ 80%), image, port', docker_ps)
noted('Tiến độ plan: số lượng theo nhóm, số plan đang mở theo trạng thái, plan xong chưa nghiệm thu (danh sách plan mở ở pane bên cạnh)', plan_board)
noted('Task được ghi log gần đây (theo ngày của mục log mới nhất)', task_activity)
noted('Đường ống plan: trạng thái, ngày log gần nhất, PR/CI, và plan nào đã sẵn sàng bắt đầu (phụ thuộc đã xong)', plan_pipeline)
noted('Phiên Claude: waiting = đang chờ bạn duyệt, working = đang chạy, idle = đã xong lượt (từ hook + log audit)', agents)
noted('Chi phí AI: dự báo và cảnh báo đang mở (cần API chạy và biến môi trường HRM_*)', cost_forecast)
noted('Tài liệu: plan đang mở chưa có overview, và TODO/TBD trong tài liệu sửa tuần này', docs_health)
noted('Các lần chạy workflow release gần nhất', release_runs)
noted('Bản release đã phát hành và các tag mới nhất', release_info)
noted('Sức khỏe API (/health/ready, /health/live) và trạng thái health của container', service_health)
noted('IIS của máy này: dịch vụ, site và app pool (cần mở WezTerm bằng quyền admin), worker w3wp, thăm dò HTTP', iis)
noted('Lưu lượng IIS (performance counter): kết nối, request/giây theo site, app pool, ứng dụng ASP.NET, hàng đợi HTTP.sys', iis_traffic)
noted('Cảnh báo và lỗi IIS 7 ngày gần đây từ Windows Event Log (WAS, AspNetCore module, ASP.NET, .NET Runtime của w3wp)', iis_events)
noted('Tài liệu .md sửa gần nhất (đường dẫn trong documentation/)', recent_docs)

----------------------------------------------------------------------------------------------------
-- Layouts (declarative; one window per workspace, built at startup or with Alt+Shift+R)
--
-- A pane node is {args = <command>, right = {size = n, node = <pane node>}, bottom = {size = n, node = <pane node>}}.
-- `size` is the share given to the NEW pane. Add a workspace by adding a spec here and an entry in `workspaces`.
--
--   HOME    Home     : needs-attention digest over Claude sessions | CI runs over PR board
--                      (the digest also feeds the "!N" markers on the workspace strip)
--   REVIEW  Review   : claude(routed) | review queue (branches with files and lines changed vs main)
--           AI-SHELL : the fixed AI shell pane (plan 047)
--   MANAGE  Overview : plan progress | plan pipeline      Cost (only with HRM_* env vars)      Activity: git graph | task activity over shell      Claude
--   BA      Docs     : claude | recent docs over docs health (missing overviews, TODO/TBD)     Shell   (cwd: documentation/)
--   OPS     Deploy   : shell | containers (state + CPU/RAM) over compose logs
--                      Health: API health | release runs over releases and tags      IIS: overview | traffic over events
--                      Audit: AI command log     Shell     Prod (red)   (cwd: deploy/)
----------------------------------------------------------------------------------------------------
local layouts = {
    dash = {
        cwd = repo,
        tabs = {
            {
                title = 'Home',
                root = {
                    args = dash_summary,
                    bottom = {size = 0.38, node = {args = agents}},
                    right = {size = 0.5, node = {args = ci_runs, bottom = {size = 0.45, node = {args = pr_board}}}},
                },
            },
        },
    },
    review = {
        cwd = repo,
        tabs = {
            {
                title = 'Review',
                root = {
                    args = claude_routed,
                    right = {size = 0.5, node = {args = review_queue}},
                },
            },
            -- eager: session.ps1 sends the commands Claude routes to the tab titled AI-SHELL, so it must be a real shell.
            {title = ai_shell_title, eager = true, root = {args = shell}},
        },
    },
    manage = {
        cwd = repo,
        tabs = {
            {
                title = 'Overview',
                root = {
                    args = plan_board,
                    right = {size = 0.55, node = {args = plan_pipeline}},
                },
            },
            {
                title = 'Activity',
                root = {
                    args = git_log,
                    right = {size = 0.45, node = {args = task_activity, bottom = {size = 0.4, node = {args = shell}}}},
                },
            },
            {title = 'Claude', root = {args = claude_plain}},
        },
    },
    ba = {
        cwd = repo .. '/documentation',
        tabs = {
            {
                title = 'Docs',
                root = {
                    args = claude_plain,
                    right = {size = 0.42, node = {args = recent_docs, bottom = {size = 0.5, node = {args = docs_health}}}},
                },
            },
            {title = 'Shell', root = {args = shell}},
        },
    },
    ops = {
        cwd = repo .. '/deploy',
        tabs = {
            {
                title = 'Deploy',
                root = {
                    args = shell,
                    right = {size = 0.6, node = {args = docker_ps, bottom = {size = 0.55, node = {args = banner('Log của docker compose (theo dõi trực tiếp)', ps(ops_log_cmd))}}}},
                },
            },
            {title = 'Health', root = {args = service_health, right = {size = 0.5, node = {args = release_runs, bottom = {size = 0.4, node = {args = release_info}}}}}},
            {title = 'IIS', root = {args = iis, right = {size = 0.55, node = {args = iis_traffic, bottom = {size = 0.45, node = {args = iis_events}}}}}},
            {title = 'Audit', root = {args = audit_log}},
            {title = 'Shell', root = {args = shell}},
            {title = 'Prod', root = {args = prod_shell}},
        },
    },
}

-- Cost needs the API and the HRM_* user env vars; without them the tab would only say "Not configured".
if (os.getenv('HRM_API_URL') or '') ~= '' and (os.getenv('HRM_API_KEY') or '') ~= '' then
    table.insert(layouts.manage.tabs, 2, {title = 'Cost', root = {args = cost_forecast}})
end

-- Tabs that contain a Claude pane ("<workspace>.<tab number>"): no snapshot, no dwell wait, no waiting for ready.
-- Entering one starts it at once (Claude has nothing useful to show as old text).
local claude_tab = {}
local function node_has_claude(node)
    if node.args == claude_routed or node.args == claude_plain then
        return true
    end
    for _, side in ipairs {'right', 'bottom'} do
        if node[side] and node_has_claude(node[side].node) then
            return true
        end
    end
    return false
end
for name, layout in pairs(layouts) do
    for ti, spec in ipairs(layout.tabs) do
        if node_has_claude(spec.root) then
            claude_tab[name .. '.' .. ti] = true
        end
    end
end

-- Every pane of a layout has a stable key "<workspace>.<tab number>.r[.right|.bottom...]". It names the pane's snapshot
-- file and travels to the pane as the environment variable AIKIT_PANE_KEY (the polling scripts write their own
-- snapshot with it). Panes that are not live yet are cmd.exe windows that print their last snapshot.
local snapshot_dir = state_dir .. '/snapshots'
local function snapshot_file(key)
    return snapshot_dir .. '/' .. key .. '.txt'
end

-- A snapshot pane runs a silent holder process (ping to loopback with its output discarded) and the snapshot text is
-- written into the terminal with Pane:inject_output. Printing the file from cmd.exe garbled Vietnamese (the console code
-- page ignored chcp 65001 under ConPTY); injecting goes straight to WezTerm, UTF-8 and colours intact (tested).
local snapshot_holder = {'cmd.exe', '/d', '/c', 'ping -t 127.0.0.1>nul'}

local function inject_snapshot(pane, key, title)
    local text = ''
    local claude = claude_tab[key:match('^(%w+%.%d+)') or '']
    if claude then
        text = '\27[90mStarting Claude ...\27[0m\r\n'
    elseif snapshots then
        local f = io.open(snapshot_file(key), 'rb')
        if f then
            text = f:read('*a') or ''
            f:close()
        end
    end
    if text == '' then
        text = '\27[90mNo snapshot of ' .. title .. ' yet - it goes live in a moment.\27[0m\r\n'
    end
    local d = pane:get_dimensions()
    wezterm.GLOBAL['ss_' .. tostring(pane:pane_id())] = d.cols .. 'x' .. d.viewport_rows
    pane:inject_output('\27[2J\27[3J\27[H' .. text)
end

-- ConPTY repaints its own (empty) screen when a pane is resized, which wiped the injected snapshot and left the tab
-- blank (panes get resized by splits and by the window maximizing). So the active tab's snapshot panes are painted
-- again whenever their size differs from the size they were last painted at.
local function repaint_snapshots(tab)
    for _, p in ipairs(tab:panes()) do
        local id = tostring(p:pane_id())
        local key, title = wezterm.GLOBAL['sk_' .. id], wezterm.GLOBAL['st_' .. id]
        if key then
            local d = p:get_dimensions()
            if wezterm.GLOBAL['ss_' .. id] ~= d.cols .. 'x' .. d.viewport_rows then
                inject_snapshot(p, key, title)
            end
        end
    end
end

local function pane_args(node, key, live, title)
    if live then
        return node.args
    end
    return snapshot_holder
end

local function populate(pane, node, cwd, key, live, title)
    wezterm.GLOBAL['pk_' .. tostring(pane:pane_id())] = key
    if live and node.args and node.args[5] and node.args[5]:find('d2F0Y2g=', 1, true) then
        wezterm.GLOBAL['w_' .. tostring(pane:pane_id())] = true -- polling pane: reports ready=1 after its first frame
    end
    if not live then
        wezterm.GLOBAL['sk_' .. tostring(pane:pane_id())] = key
        wezterm.GLOBAL['st_' .. tostring(pane:pane_id())] = title
        inject_snapshot(pane, key, title)
    end
    for _, side in ipairs {{'right', 'Right'}, {'bottom', 'Bottom'}} do
        local child = node[side[1]]
        if child then
            local child_key = key .. '.' .. side[1]
            local new_pane = pane:split {
                direction = side[2],
                size = child.size,
                cwd = cwd,
                args = pane_args(child.node, child_key, live, title),
                set_environment_variables = {AIKIT_PANE_KEY = child_key},
            }
            populate(new_pane, child.node, cwd, child_key, live, title)
        end
    end
end

-- live_first: the first tab starts real (the workspace you start in, and Home). Every other tab is a snapshot until you
-- stay on it (lazy_tabs), except tabs marked eager.
local function build_workspace(name, live_first)
    local layout = layouts[name]
    local window, first_tab
    for ti, spec in ipairs(layout.tabs) do
        local live = (ti == 1 and live_first == true) or not lazy_tabs or spec.eager == true
        local key = name .. '.' .. ti .. '.r'
        local params = {
            cwd = layout.cwd,
            args = pane_args(spec.root, key, live, spec.title),
            set_environment_variables = {AIKIT_PANE_KEY = key},
        }
        local tab, pane
        if ti == 1 then
            params.workspace = name
            tab, pane, window = wezterm.mux.spawn_window(params)
            first_tab = tab
        else
            tab, pane = window:spawn_tab(params)
        end
        tab:set_title(spec.title)
        populate(pane, spec.root, layout.cwd, key, live, spec.title)
        if not live then
            wezterm.GLOBAL['lazy_' .. tostring(tab:tab_id())] = name .. '|' .. ti
        end
    end
    first_tab:activate()
    return window
end

-- Called from update-status with the active pane. When that pane belongs to a snapshot tab and you have stayed on it for
-- lazy_dwell_ticks ticks (about 1 s), build the real tab, put it at the snapshot tab's position, and close the snapshot.
-- Only the tab of the workspace you are looking at counts, so flying through tabs starts nothing.
local dwell = {tab = nil, n = 0}
local function materialize_lazy_tab(window, pane)
    local tab = pane:tab()
    if not tab then
        return
    end
    local key = wezterm.GLOBAL['lazy_' .. tostring(tab:tab_id())]
    if not key then
        return
    end
    repaint_snapshots(tab)
    if wezterm.GLOBAL['bld_' .. tostring(tab:tab_id())] then
        return -- the live tab is already being built behind the snapshot
    end
    local name0, index0 = key:match('^(%w+)|(%d+)$')
    local is_claude = name0 ~= nil and claude_tab[name0 .. '.' .. index0] == true
    if not is_claude and (wezterm.GLOBAL.pend or '') ~= '' then
        return -- one tab at a time: several ConPTY sessions starting together is what froze the GUI
    end
    if tab:window():get_workspace() ~= wezterm.mux.get_active_workspace() then
        return
    end
    if dwell.tab ~= tab:tab_id() then
        dwell.tab, dwell.n = tab:tab_id(), 0
    end
    dwell.n = dwell.n + 1
    if dwell.n < (is_claude and 1 or lazy_dwell_ticks) then
        return
    end
    dwell.tab, dwell.n = nil, 0
    wezterm.GLOBAL['bld_' .. tostring(tab:tab_id())] = true -- first: update-status fires every 300 ms
    local name, index = key:match('^(%w+)|(%d+)$')
    local layout = name and layouts[name]
    local spec = layout and layout.tabs[tonumber(index)]
    if not spec then
        return
    end
    local mux_window = tab:window()
    local root_key = name .. '.' .. index .. '.r'
    local new_tab, new_pane = mux_window:spawn_tab {
        cwd = layout.cwd,
        args = spec.root.args,
        set_environment_variables = {AIKIT_PANE_KEY = root_key},
    }
    populate(new_pane, spec.root, layout.cwd, root_key, true, spec.title)
    new_tab:set_title(spec.title)
    -- Build the real tab BEHIND the snapshot: spawning activated it, so go back to the snapshot tab at once. The swap
    -- happens in finish_pending when every polling pane has drawn its first frame (a live pane is blank for a few
    -- seconds while pwsh starts and git / gh run, which is the delay the snapshots exist to hide).
    pane:activate()
    -- wezterm.GLOBAL tables are proxies (table.insert on them fails), so the list is one plain string: "new:old:time;".
    -- Claude tabs get time 0, which finish_pending treats as already timed out: swapped in the same tick.
    wezterm.GLOBAL.pend = (wezterm.GLOBAL.pend or '') .. ('%d:%d:%d;'):format(new_tab:tab_id(), tab:tab_id(), is_claude and 0 or os.time())
end

-- CloseCurrentPane closes the window's ACTIVE pane whatever pane is passed (tested), so each pane of the snapshot tab is
-- activated first. The tab you were on stays the active one (the new tab if it was the snapshot).
local function swap_tabs(window, old_tab, new_tab)
    local mux_window = old_tab:window()
    local prev = mux_window:active_tab()
    local was_on_old = prev ~= nil and prev:tab_id() == old_tab:tab_id()
    local position
    for i, t in ipairs(mux_window:tabs()) do
        if t:tab_id() == old_tab:tab_id() then
            position = i - 1
        end
    end
    new_tab:activate()
    if position then
        window:perform_action(act.MoveTab(position), new_tab:active_pane())
    end
    -- Do NOT close the snapshot panes from the GUI thread: tearing down several ConPTY sessions inside update-status
    -- froze WezTerm ("Application Hang", AppHangXProcB1 waiting on OpenConsole.exe). Kill their holder processes from
    -- a background process instead; a pane whose process exits closes itself (default exit_behavior).
    local args = {'taskkill', '/F', '/T'}
    local pids = 0
    for _, op in ipairs(old_tab:panes()) do
        local ok, info = pcall(op.get_foreground_process_info, op)
        if ok and info and info.pid then
            table.insert(args, '/PID')
            table.insert(args, tostring(info.pid))
            pids = pids + 1
        end
    end
    if pids > 0 then
        wezterm.background_child_process(args)
    end
    wezterm.GLOBAL['lazy_' .. tostring(old_tab:tab_id())] = nil
    wezterm.GLOBAL['bld_' .. tostring(old_tab:tab_id())] = nil
    if was_on_old or not prev then
        new_tab:activate()
    else
        prev:activate()
    end
end

local pending_timeout = 20 -- seconds; swap anyway so a pane that never reports ready cannot keep a snapshot forever
local function finish_pending(window)
    local text = wezterm.GLOBAL.pend
    if not text or text == '' then
        return
    end
    local keep = ''
    local my_window = window:mux_window():window_id()
    for a, b, c in text:gmatch('(%d+):(%d+):(%d+);') do
        local p = {new = tonumber(a), old = tonumber(b), t = tonumber(c)}
        local ok_new, new_tab = pcall(wezterm.mux.get_tab, p.new)
        local ok_old, old_tab = pcall(wezterm.mux.get_tab, p.old)
        if ok_new and ok_old and new_tab and old_tab then
            local ready = os.time() - p.t >= pending_timeout
            if not ready then
                ready = true
                for _, np in ipairs(new_tab:panes()) do
                    if wezterm.GLOBAL['w_' .. tostring(np:pane_id())] and np:get_user_vars().ready ~= '1' then
                        ready = false
                    end
                end
            end
            if ready and old_tab:window():window_id() == my_window then
                swap_tabs(window, old_tab, new_tab)
            else
                keep = keep .. ('%d:%d:%d;'):format(p.new, p.old, p.t)
            end
        end
    end
    wezterm.GLOBAL.pend = keep
end

local function record_ai_shell_state()
    -- Lets session.ps1 save the AI-SHELL pane id to its state file once the tab exists; retries while the GUI settles.
    local script = ([[for ($i = 0; $i -lt 10; $i++) {
  Start-Sleep -Seconds 2
  $r = & "%s/session.ps1" -NoCreate 2>$null
  if ($r) { break }
}]]):format(wez_scripts)
    wezterm.background_child_process {'pwsh.exe', '-NoLogo', '-NoProfile', '-Command', script}
end

local function read_last_workspace()
    local f = io.open(last_workspace_file, 'r')
    if not f then
        return default_workspace
    end
    local name = (f:read('*l') or ''):gsub('%s+', '')
    f:close()
    return layouts[name] and name or default_workspace
end

local function save_last_workspace(name)
    -- Plain file write only: the directory is created once at startup. Never spawn a process here, this runs on the
    -- GUI thread at every workspace switch and a synchronous child process freezes the window.
    local f = io.open(last_workspace_file, 'w')
    if f then
        f:write(name)
        f:close()
    end
end

-- Workspaces are built on demand: the one you open first appears right away, the others are built in the background
-- one by one (or the moment you switch to one that is not ready yet). wezterm.GLOBAL survives config reloads.

-- A new mux window may not have its GUI window yet, so retry a few times.
local function maximize(window, tries)
    tries = tries or 8
    -- gui_window() RAISES while the new mux window has no GUI window yet. Uncaught, it aborted the Alt+N key handler
    -- right after the workspace was built, before the switch, so the first press only built and the second switched.
    local ok, gui = pcall(window.gui_window, window)
    if ok and gui then
        gui:maximize()
    elseif tries > 0 then
        wezterm.time.call_after(0.4, function()
            maximize(window, tries - 1)
        end)
    end
end

local function workspace_has_window(name)
    for _, w in ipairs(wezterm.mux.all_windows()) do
        if w:get_workspace() == name then
            return true
        end
    end
    return false
end

-- Builds the workspace unless it already has a window; closing its last window and pressing Alt+N rebuilds it.
-- live_first: start the first tab for real (workspace you start in, Home). Otherwise even the first tab shows its
-- snapshot and goes live once you stay on it.
local function ensure_workspace(name, live_first)
    if wezterm.GLOBAL['building_' .. name] or workspace_has_window(name) then
        wezterm.GLOBAL['built_' .. name] = true
        return
    end
    wezterm.GLOBAL['building_' .. name] = true
    local ok, window = pcall(build_workspace, name, live_first)
    wezterm.GLOBAL['building_' .. name] = false
    if not ok then
        wezterm.log_error('build_workspace(' .. name .. ') failed: ' .. tostring(window))
        return
    end
    wezterm.GLOBAL['built_' .. name] = true
    maximize(window)
    if name == 'review' then
        record_ai_shell_state()
    end
end

wezterm.on('gui-startup', function(cmd)
    wezterm.background_child_process {'pwsh.exe', '-NoLogo', '-NoProfile', '-Command',
                                      ("New-Item -ItemType Directory -Force -Path '%s','%s/snapshots','%s/sleep' | Out-Null; Remove-Item '%s/sleep/*' -Force -ErrorAction SilentlyContinue"):format(state_dir, state_dir, state_dir, state_dir)}
    local first = read_last_workspace()
    ensure_workspace(first, true) -- opens straight into the workspace you left, first tab live
    wezterm.mux.set_active_workspace(first)
    -- Everything else is built in the background one second apart, unless workspaces are lazy: then only the
    -- background_workspaces are (the rest wait for Alt+N).
    local background = {}
    for _, name in ipairs(background_workspaces) do
        background[name] = true
    end
    local delay = 0
    for _, name in ipairs(workspace_order) do
        if name ~= first and (not lazy_workspaces or background[name]) then
            delay = delay + 1
            wezterm.time.call_after(delay, function()
                ensure_workspace(name, background[name] == true) -- background workspaces (Home) run live
            end)
        end
    end
end)

-- A GUI window only exists after startup, so maximize the windows here (not inside gui-startup).
-- Only the first attach: later attaches must not undo a size you set by hand.
local maximized_once = false
wezterm.on('gui-attached', function(domain)
    if maximized_once then
        return
    end
    maximized_once = true
    for _, w in ipairs(wezterm.mux.all_windows()) do
        local ok, gui = pcall(w.gui_window, w)
        if ok and gui then
            gui:maximize()
        end
    end
end)

----------------------------------------------------------------------------------------------------
-- Tab and status bars
----------------------------------------------------------------------------------------------------
wezterm.on('format-tab-title', function(tab, tabs, panes, cfg, hover, max_width)
    local title = tab.tab_title ~= '' and tab.tab_title or tab.active_pane.title
    local bg, fg = colors.surface, colors.subtle
    if tab.is_active then
        -- The active tab takes the color of its workspace.
        local mux_window = wezterm.mux.get_window(tab.window_id)
        local ws = mux_window and workspaces[mux_window:get_workspace()]
        bg, fg = ws and ws.color or colors.text, colors.base
    elseif hover then
        fg = colors.text
    end
    if title == ai_shell_title then
        fg = tab.is_active and colors.base or '#fab387'
    end
    if title == 'Prod' then
        bg, fg = colors.red, colors.base
    end
    -- A dot marks a background tab where claude/a shell printed something new (watch panes are ignored).
    local unseen = false
    if not tab.is_active then
        for _, p in ipairs(panes) do
            local role = p.user_vars and p.user_vars.role
            if p.has_unseen_output and role ~= 'watch' and role ~= 'view' and not wezterm.GLOBAL['lazy_' .. tostring(tab.tab_id)] then
                unseen = true
            end
        end
    end
    return {
        {Background = {Color = bg}},
        {Foreground = {Color = fg}},
        {Text = ' ' .. (tab.tab_index + 1) .. ' ' .. wezterm.truncate_right(title, math.max(1, max_width - 7)) .. (unseen and ' ●' or '') .. ' '},
    }
end)

local function cwd_path(pane)
    local ok, url = pcall(pane.get_current_working_dir, pane) -- the pane may have just been closed (tab swap)
    if not ok or not url then
        return nil
    end
    local path = url.file_path or tostring(url)
    return (path:gsub('^/(%a:)', '%1'))
end

local function read_first_line(path)
    local f = io.open(path, 'r')
    if not f then
        return nil
    end
    local line = f:read('*l')
    f:close()
    return line
end

-- Branch name (or short sha) from a HEAD line.
local function branch_of(head)
    return head:match('ref: refs/heads/(.+)') or head:sub(1, 7)
end

-- Walks up from path looking for a git dir (no process spawn); returns repo name and branch.
-- Handles linked worktrees, where `.git` is a file holding `gitdir: <path>`. Results are cached for 3s because
-- update-status runs every second.
local git_cache = {}
local function git_info(path)
    local cached = git_cache[path]
    if cached and os.time() - cached.at < 3 then
        return cached.name, cached.branch
    end

    local dir, name, branch = path, nil, nil
    while dir and dir ~= '' do
        local head = read_first_line(dir .. '/.git/HEAD')
        if not head then
            local pointer = read_first_line(dir .. '/.git')
            local gitdir = pointer and pointer:match('^gitdir:%s*(.+)$')
            if gitdir then
                if not gitdir:match('^%a:') and not gitdir:match('^/') then
                    gitdir = dir .. '/' .. gitdir
                end
                head = read_first_line(gitdir .. '/HEAD')
            end
        end
        if head then
            name, branch = dir:match('([^/\\]+)$'), branch_of(head)
            break
        end
        local parent = dir:match('^(.*)[/\\][^/\\]+$')
        if parent == dir then
            break
        end
        dir = parent
    end

    git_cache[path] = {at = os.time(), name = name, branch = branch}
    return name, branch
end

local function looks_like_prod(text)
    text = text:lower()
    for _, p in ipairs(prod_patterns) do
        if text:find('%f[%w]' .. p .. '%f[%W]') then
            return true
        end
    end
    return false
end

-- View-only panes (git, worktrees, docker, logs...) carry the user var role=watch or role=view. WezTerm cannot make a pane
-- unfocusable, so when one becomes active (click or arrow keys) focus goes straight back to the last interactive pane
-- of that tab. Tabs made only of view-only panes (Overview, Audit) keep focus where it is. Scrolling with the mouse wheel
-- still works over them.
local view_only_roles = {watch = true, view = true}
local last_interactive = {} -- tab id -> pane id

local function is_view_only(pane)
    local ok, vars = pcall(function()
        return pane:get_user_vars()
    end)
    return ok and type(vars) == 'table' and view_only_roles[vars.role] == true
end

-- Snapshot of the panes WezTerm has to capture itself (claude, shells): the visible text, plain. The polling scripts write
-- their own coloured snapshot, so view-only panes are skipped. Called when you leave a workspace and on Ctrl+Alt+Q.
local function write_snapshot(key, text)
    text = text:gsub('%s+$', ''):gsub('\r?\n', '\r\n')
    local f = io.open(snapshot_file(key), 'w')
    if f then
        f:write('\27[90m-- snapshot ' .. os.date('%m-%d %H:%M') .. ' (not live) --\27[0m\r\n' .. text .. '\r\n')
        f:close()
    end
end

local function snapshot_workspace(name)
    if not snapshots then
        return
    end
    for _, w in ipairs(wezterm.mux.all_windows()) do
        if w:get_workspace() == name then
            for _, tab in ipairs(w:tabs()) do
                -- A tab that is still a snapshot keeps the file it already has.
                if not wezterm.GLOBAL['lazy_' .. tostring(tab:tab_id())] then
                    for _, p in ipairs(tab:panes()) do
                        local key = wezterm.GLOBAL['pk_' .. tostring(p:pane_id())]
                        if key and not is_view_only(p) and not claude_tab[key:match('^(%w+%.%d+)') or ''] then
                            local ok, text = pcall(function()
                                return p:get_lines_as_text(p:get_dimensions().viewport_rows)
                            end)
                            if ok and type(text) == 'string' and text:match('%S') then
                                write_snapshot(key, text)
                            end
                        end
                    end
                end
            end
        end
    end
end

local function bounce_off_view_only(pane)
    local tab = pane:tab()
    if not tab then
        return
    end
    local tab_key = tostring(tab:tab_id())
    if not is_view_only(pane) then
        last_interactive[tab_key] = pane:pane_id()
        return
    end
    local fallback
    for _, info in ipairs(tab:panes_with_info()) do
        if not is_view_only(info.pane) then
            if info.pane:pane_id() == last_interactive[tab_key] then
                info.pane:activate()
                return
            end
            fallback = fallback or info.pane
        end
    end
    if fallback then
        fallback:activate()
    end
end

-- Counts of things that need you, per workspace, written by the Home summary pane (dash-summary.ps1) to
-- %LOCALAPPDATA%/AiKit/state/attention.json. Ignored when older than 3 minutes (the pane stopped), cached for 3 s.
local attention_file = (os.getenv('LOCALAPPDATA') or '.') .. '/AiKit/state/attention.json'
local attention_cache = {at = 0, counts = {}}

-- Claude sessions waiting for you: state files written by agent-state.exe from the Claude Code hooks (see agents.ps1).
-- Each new "waiting" gets one toast that names the folder and the message; the session counts toward REVIEW's "!N".
local agents_dir = (os.getenv('LOCALAPPDATA') or '.') .. '/AiKit/agents'
local function waiting_sessions(window)
    local waiting = 0
    local ok, files = pcall(wezterm.read_dir, agents_dir)
    if not ok or type(files) ~= 'table' then
        return 0
    end
    local notified = wezterm.GLOBAL.notified or {}
    local changed = false
    for _, path in ipairs(files) do
        if path:lower():match('%.json$') then
            local f = io.open(path, 'r')
            if f then
                local text = f:read('*a')
                f:close()
                local pok, s = pcall(wezterm.json_parse, text)
                if pok and type(s) == 'table' and s.state == 'waiting' and s.epoch and os.time() - s.epoch < 4 * 3600 then
                    waiting = waiting + 1
                    local key = tostring(s.session_id) .. ':' .. string.format('%d', s.epoch)
                    if not notified[key] and os.time() - s.epoch < 120 then
                        notified[key] = true
                        changed = true
                        local where = tostring(s.cwd or ''):match('([^/\\]+)$') or 'Claude'
                        window:toast_notification('Claude is waiting: ' .. where, tostring(s.message or ''), nil, 6000)
                    end
                end
            end
        end
    end
    if changed then
        wezterm.GLOBAL.notified = notified
    end
    return waiting
end

local function read_attention(window)
    if os.time() - attention_cache.at < 3 then
        return attention_cache.counts
    end
    attention_cache.at = os.time()
    local counts = {}
    local f = io.open(attention_file, 'r')
    if f then
        local text = f:read('*a')
        f:close()
        local ok, data = pcall(wezterm.json_parse, text)
        if ok and type(data) == 'table' and data.epoch and os.time() - data.epoch < 180 and type(data.counts) == 'table' then
            for k, v in pairs(data.counts) do
                counts[k] = tonumber(v) or 0
            end
        end
    end
    counts.review = (counts.review or 0) + waiting_sessions(window)
    attention_cache.counts = counts
    return counts
end

-- Tab sleep (see sleep_minutes). A sleeping tab's polling panes find a file named after their pane key in AiKit/sleep.
local sleep_dir = state_dir .. '/sleep'
local background_set = {}
for _, n in ipairs(background_workspaces) do
    background_set[n] = true
end

local function set_tab_sleep(tab, on)
    for _, p in ipairs(tab:panes()) do
        local id = tostring(p:pane_id())
        local key = wezterm.GLOBAL['pk_' .. id]
        if key and wezterm.GLOBAL['w_' .. id] then
            if on then
                local f = io.open(sleep_dir .. '/' .. key, 'w')
                if f then
                    f:write('1')
                    f:close()
                end
            else
                os.remove(sleep_dir .. '/' .. key)
            end
        end
    end
    wezterm.GLOBAL['zz_' .. tostring(tab:tab_id())] = on or nil
end

local last_sleep_scan = 0
local function manage_sleep(pane)
    if sleep_minutes <= 0 then
        return
    end
    local now = os.time()
    local viewed = pane:tab()
    local viewed_id = viewed and viewed:tab_id()
    if viewed then
        wezterm.GLOBAL['seen_' .. tostring(viewed_id)] = now
        if wezterm.GLOBAL['zz_' .. tostring(viewed_id)] then
            set_tab_sleep(viewed, false) -- you came back: wake it now
        end
    end
    if now - last_sleep_scan < 30 then
        return
    end
    last_sleep_scan = now
    local active_ws = wezterm.mux.get_active_workspace()
    for _, w in ipairs(wezterm.mux.all_windows()) do
        local ws = w:get_workspace()
        if not background_set[ws] then
            for _, tab in ipairs(w:tabs()) do
                local id = tostring(tab:tab_id())
                local looked_at = ws == active_ws and tab:tab_id() == viewed_id
                if not looked_at and not wezterm.GLOBAL['zz_' .. id] then
                    local seen = wezterm.GLOBAL['seen_' .. id]
                    if not seen then
                        wezterm.GLOBAL['seen_' .. id] = now
                    elseif now - seen >= sleep_minutes * 60 then
                        set_tab_sleep(tab, true)
                    end
                end
            end
        end
    end
end

local current_workspace = nil
wezterm.on('update-status', function(window, pane)
    pcall(manage_sleep, pane)
    bounce_off_view_only(pane)
    materialize_lazy_tab(window, pane)
    finish_pending(window)
    local attention = read_attention(window)
    -- Left: workspace switcher strip, active one highlighted.
    local active = window:active_workspace()
    if active ~= current_workspace then
        if current_workspace and layouts[current_workspace] then
            wezterm.GLOBAL.previous_workspace = current_workspace -- for the Alt+` back-and-forth toggle
            snapshot_workspace(current_workspace) -- the workspace you just left: keep what it showed
        end
        current_workspace = active
        if layouts[active] then
            save_last_workspace(active)
        end
    end
    local left = {}
    for i, name in ipairs(workspace_order) do
        local ws = workspaces[name]
        if name == active then
            table.insert(left, {Background = {Color = ws.color}})
            table.insert(left, {Foreground = {Color = colors.base}})
        else
            table.insert(left, {Background = {Color = colors.surface}})
            table.insert(left, {Foreground = {Color = colors.subtle}})
        end
        local ready = wezterm.GLOBAL['built_' .. name] and workspace_has_window(name)
        local n = name ~= active and math.floor(tonumber(attention[name]) or 0) or 0
        local mark = n > 0 and (' !' .. string.format('%d', n)) or ''
        if n > 0 then
            -- The workspace needs you: orange label on the same background.
            table.insert(left, {Foreground = {Color = '#fab387'}})
        end
        table.insert(left, {Text = (' Alt+%s %s%s%s '):format(workspace_keys[name], ws.label, mark, ready and '' or ' ...')})
    end
    table.insert(left, {Background = {Color = colors.base}})
    table.insert(left, {Text = ' '})
    window:set_left_status(wezterm.format(left))

    -- Right: repo @ branch, red PROD marker when the cwd or pane title (e.g. an ssh session) looks like production.
    local path = cwd_path(pane)
    local repo_name, branch
    if path then
        repo_name, branch = git_info(path)
    end
    local label = repo_name and (repo_name .. ' @ ' .. branch) or (path and path:match('([^/\\]+)$')) or ''
    local role_ok, vars = pcall(function()
        return pane:get_user_vars()
    end)
    local is_prod = (role_ok and type(vars) == 'table' and vars.role == 'prod')
        or (path and looks_like_prod(path))
        or looks_like_prod(select(2, pcall(pane.get_title, pane)) or '')
    window:set_right_status(wezterm.format {
        {Background = {Color = is_prod and colors.red or colors.surface}},
        {Foreground = {Color = is_prod and colors.base or colors.text}},
        {Text = ' ' .. (is_prod and 'PROD ' or '') .. label .. ' '},
    })
end)

----------------------------------------------------------------------------------------------------
-- Keys
--   Alt+1..5              switch workspace (Home / Review / Manage / BA / Ops)
--   Alt+W                 fuzzy workspace list
--   Alt+A                 jump to AI-SHELL (creates it if missing)
--   Alt+Shift+R           close and rebuild the current workspace (also fixes a dead pane)
--   Alt+`                 toggle back to the previous workspace
--   Alt+Z / Alt+F         toggle pane zoom / full screen
--   Alt+O / Alt+B         toggle opaque window / hide tab bar
--   Alt+D                 pick a worktree branch, open its diff against main in a new tab
--   Ctrl+Alt+P            command palette (includes the review / open entries added here)
--   Alt+T                 new task tab: claude + live log.md of a plan id / Jira key
--   Ctrl+Alt+Arrows       move between panes        Ctrl+Alt+Shift+Arrows  resize pane
--   Ctrl+Alt+Q            quit WezTerm: closes all workspace windows at once
--   Ctrl+Alt+Shift+K      FORCE kill WezTerm and all its panes, no prompts (unsaved claude work is lost)
--   Alt+Z                 zoom the current pane    Alt+\ / Alt+-     split right / below
--   Alt+X / Alt+Shift+X   close pane / tab          Alt+R             rename tab
--   Ctrl+1..9             switch tab                    Ctrl+Alt+P    command palette
-- (Plain Alt+Arrows are left free for PSReadLine and Claude Code word movement.)
----------------------------------------------------------------------------------------------------
-- Looks for the AI-SHELL tab in the review workspace without relying on the workspace switch having finished.
local function find_ai_shell()
    for _, w in ipairs(wezterm.mux.all_windows()) do
        if w:get_workspace() == 'review' then
            for _, tab in ipairs(w:tabs()) do
                if tab:get_title() == ai_shell_title then
                    return tab, w
                end
            end
            return nil, w
        end
    end
    return nil, nil
end

local function goto_ai_shell()
    return wezterm.action_callback(function(window, pane)
        local tab, review_window = find_ai_shell()
        if not tab then
            if review_window then
                tab = review_window:spawn_tab {cwd = repo, args = shell}
            else
                ensure_workspace('review')
                tab = find_ai_shell()
            end
            if tab then
                tab:set_title(ai_shell_title)
                record_ai_shell_state()
            end
        end
        window:perform_action(act.SwitchToWorkspace {name = 'review'}, pane)
        if tab then
            tab:activate()
        end
    end)
end

-- Quick on/off toggles. Overrides are per window and last until the config reloads or WezTerm restarts.
local function toggle_override(key, on_value, off_value)
    return wezterm.action_callback(function(window, pane)
        local o = window:get_config_overrides() or {}
        if o[key] == on_value then
            o[key] = off_value
        else
            o[key] = on_value
        end
        window:set_config_overrides(o)
    end)
end

-- Alt+`: jump back to the workspace you were in before (press again to return).
local function toggle_previous_workspace()
    return wezterm.action_callback(function(window, pane)
        local name = wezterm.GLOBAL.previous_workspace
        if name and layouts[name] then
            ensure_workspace(name)
            window:perform_action(act.SwitchToWorkspace {name = name}, pane)
        end
    end)
end

-- Toast when a pane that is not in front rings the bell (claude can ring it when it needs you).
wezterm.on('bell', function(window, pane)
    if pane:pane_id() ~= window:active_pane():pane_id() or not window:is_focused() then
        window:toast_notification('WezTerm', 'Needs attention: ' .. (pane:get_title() or 'pane'), nil, 4000)
    end
end)

-- Alt+T: new tab for a plan id or Jira key: claude on the left, that task's log.md followed live on the right.
-- The log is found under documentation/plan-tasks or documentation/jira-tasks by folder name; until it exists the pane waits.
local function task_log_cmd(id)
    return banner('Log của task này (log.md), theo dõi trực tiếp', ps(([[$id = '%s'; $roots = '%s/documentation/plan-tasks', '%s/documentation/jira-tasks'
while ($true) {
  $f = Get-ChildItem $roots -Recurse -Filter log.md -ErrorAction SilentlyContinue | Where-Object { $_.Directory.Name -like "*$id*" } | Select-Object -First 1
  if ($f) { Get-Content $f.FullName -Wait -Tail 40 } else { Write-Host "Waiting for the log of $id ..." -ForegroundColor DarkGray; Start-Sleep 5 }
}]]):format(id, repo, repo)))
end

local function open_task_tab()
    return act.PromptInputLine {
        description = 'Plan id or Jira key (e.g. 047, YT-2597)',
        action = wezterm.action_callback(function(window, pane, line)
            local id = line and line:gsub('[^%w%-_%.]', '') or ''
            if id == '' then
                return
            end
            local tab, claude = window:mux_window():spawn_tab {cwd = repo, args = claude_plain}
            tab:set_title(id)
            claude:split {direction = 'Right', size = 0.4, cwd = repo, args = task_log_cmd(id)}
            tab:activate()
        end),
    }
end

local function rebuild_workspace()
    return wezterm.action_callback(function(window, pane)
        local name = window:active_workspace()
        if not layouts[name] then
            return
        end
        -- Collect the old windows first, build the new one, then close every old pane (no wezterm cli: it cannot
        -- always reach the GUI socket from a background process).
        local old = {}
        for _, w in ipairs(wezterm.mux.all_windows()) do
            if w:get_workspace() == name then
                table.insert(old, w)
            end
        end
        local new_window = build_workspace(name, true)
        maximize(new_window)
        for _, w in ipairs(old) do
            local ok, gui = pcall(w.gui_window, w)
            if not ok then
                gui = nil
            end
            for _, tab in ipairs(w:tabs()) do
                for _, p in ipairs(tab:panes()) do
                    if gui then
                        gui:perform_action(act.CloseCurrentPane {confirm = false}, p)
                    end
                end
            end
        end
        if name == 'review' then
            record_ai_shell_state()
        end
    end)
end

-- Alt+D: pick a worktree branch and open its changes against main (stat, then the full diff) in a new tab.
-- Scroll with the mouse wheel or Shift+PageUp; the tab is a normal shell afterwards.
local function open_branch_diff()
    return wezterm.action_callback(function(window, pane)
        local ok, out = wezterm.run_child_process {'git', '-C', repo, 'worktree', 'list', '--porcelain'}
        if not ok then
            window:toast_notification('WezTerm', 'git worktree list failed', nil, 4000)
            return
        end
        local choices, path = {}, nil
        for line in (out .. '\n'):gmatch('([^\r\n]*)\r?\n') do
            local p = line:match('^worktree (.+)$')
            if p then
                path = p
            end
            local b = line:match('^branch refs/heads/(.+)$')
            if b and path and b ~= 'main' then
                table.insert(choices, {id = path, label = b})
            end
        end
        if #choices == 0 then
            window:toast_notification('WezTerm', 'No worktree branch other than main', nil, 3000)
            return
        end
        window:perform_action(act.InputSelector {
            title = 'Diff a branch against main',
            choices = choices,
            fuzzy = true,
            action = wezterm.action_callback(function(w, p, id, label)
                if not id then
                    return
                end
                local tab = w:mux_window():spawn_tab {
                    cwd = id,
                    args = ps('[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false); '
                        .. 'git --no-pager diff --stat main...HEAD; git --no-pager diff --color=always main...HEAD'),
                }
                tab:set_title('diff ' .. wezterm.truncate_right(label, 18))
                tab:activate()
            end),
        }, pane)
    end)
end

-- Ctrl+Alt+P palette: extra entries for the things done most often.
wezterm.on('augment-command-palette', function(window, pane)
    local function gh_tab(command)
        return act.SpawnCommandInNewTab {cwd = repo, args = {'pwsh.exe', '-NoLogo', '-Command', command}}
    end
    local function open(path)
        return wezterm.action_callback(function()
            wezterm.open_with(path)
        end)
    end
    local local_app = os.getenv('LOCALAPPDATA') or '.'
    return {
        {brief = 'Review: diff a branch against main', action = open_branch_diff()},
        {brief = 'Review: open pull requests in the browser', action = gh_tab('gh pr list --web')},
        {brief = 'Review: open the repository on GitHub', action = gh_tab('gh repo view --web')},
        {brief = 'Task: new tab for a plan id / Jira key', action = open_task_tab()},
        {brief = 'Workspace: rebuild the current workspace', action = rebuild_workspace()},
        {brief = 'Open: plans folder', action = open(repo .. '/documentation/plans')},
        {brief = 'Open: AI audit log folder', action = open(local_app .. '/AiKit/audit')},
        {brief = 'Open: WezTerm config', action = open(wezterm.config_file)},
    }
end)

config.keys = {
    {key = 'd', mods = 'ALT', action = open_branch_diff()},
    {key = 'w', mods = 'ALT', action = act.ShowLauncherArgs {flags = 'FUZZY|WORKSPACES'}},
    {key = 'a', mods = 'ALT', action = goto_ai_shell()},
    {key = 'R', mods = 'ALT|SHIFT', action = rebuild_workspace()},
    -- Quit: keep a snapshot of every workspace first, then close every workspace window at once.
    {key = 'q', mods = 'CTRL|ALT', action = wezterm.action_callback(function(window, pane)
        for _, name in ipairs(workspace_order) do
            snapshot_workspace(name)
        end
        window:perform_action(act.QuitApplication, pane)
    end)},
    -- Force kill: ends WezTerm and every pane process at once, no prompts. Use when a pane hangs and Ctrl+Alt+Q does not close it.
    {key = 'k', mods = 'CTRL|ALT|SHIFT', action = wezterm.action_callback(function()
        wezterm.background_child_process {'taskkill.exe', '/F', '/T', '/IM', 'wezterm-gui.exe'}
    end)},
    {key = 't', mods = 'ALT', action = open_task_tab()},
    -- Quick toggles
    {key = '`', mods = 'ALT', action = toggle_previous_workspace()},
    {key = 'f', mods = 'ALT', action = act.ToggleFullScreen},
    {key = 'o', mods = 'ALT', action = toggle_override('window_background_opacity', 1.0, 0.95)},
    {key = 'b', mods = 'ALT', action = toggle_override('enable_tab_bar', false, true)},
    {key = 'z', mods = 'ALT', action = act.TogglePaneZoomState},
    {key = '\\', mods = 'ALT', action = act.SplitHorizontal {domain = 'CurrentPaneDomain'}},
    {key = '-', mods = 'ALT', action = act.SplitVertical {domain = 'CurrentPaneDomain'}},
    {key = 'x', mods = 'ALT', action = act.CloseCurrentPane {confirm = false}},
    {key = 'X', mods = 'ALT|SHIFT', action = act.CloseCurrentTab {confirm = false}},
    {
        key = 'r',
        mods = 'ALT',
        action = act.PromptInputLine {
            description = 'Tab title',
            action = wezterm.action_callback(function(window, pane, line)
                if line and line ~= '' then
                    window:active_tab():set_title(line)
                end
            end),
        },
    },
    {key = 'LeftArrow', mods = 'CTRL|ALT', action = act.ActivatePaneDirection 'Left'},
    {key = 'RightArrow', mods = 'CTRL|ALT', action = act.ActivatePaneDirection 'Right'},
    {key = 'UpArrow', mods = 'CTRL|ALT', action = act.ActivatePaneDirection 'Up'},
    {key = 'DownArrow', mods = 'CTRL|ALT', action = act.ActivatePaneDirection 'Down'},
    {key = 'LeftArrow', mods = 'CTRL|ALT|SHIFT', action = act.AdjustPaneSize {'Left', 3}},
    {key = 'RightArrow', mods = 'CTRL|ALT|SHIFT', action = act.AdjustPaneSize {'Right', 3}},
    {key = 'UpArrow', mods = 'CTRL|ALT|SHIFT', action = act.AdjustPaneSize {'Up', 2}},
    {key = 'DownArrow', mods = 'CTRL|ALT|SHIFT', action = act.AdjustPaneSize {'Down', 2}},
    {key = 'p', mods = 'CTRL|ALT', action = act.ActivateCommandPalette},
}
for i = 1, 9 do
    table.insert(config.keys, {key = tostring(i), mods = 'CTRL', action = act.ActivateTab(i - 1)})
end
for _, name in ipairs(workspace_order) do
    table.insert(config.keys, {
        key = workspace_keys[name],
        mods = 'ALT',
        action = wezterm.action_callback(function(window, pane)
            ensure_workspace(name)
            window:perform_action(act.SwitchToWorkspace {name = name}, pane)
        end),
    })
end

return config
