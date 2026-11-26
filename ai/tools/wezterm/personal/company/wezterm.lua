local wezterm = require 'wezterm'
local mux = wezterm.mux
local act = wezterm.action
local config = wezterm.config_builder()

-- Home folder with forward slashes (wezterm.home_dir uses backslashes on Windows).
local home = (wezterm.home_dir:gsub('\\', '/'))

-- Company workspace: the Membership, Ticketing and Stock repos (Bitbucket) and the Jira task logs in documentation/.
-- Use forward slashes on Windows.
local company_root = home .. '/source/repos/Claude'
-- Pane scripts (git, Bitbucket pull requests, Jira) live outside the config: ~/.wezterm-panes/<name>.ps1.
local panes_dir = home .. '/.wezterm-panes'

----------------------------------------------------------------------------------------------------
-- Appearance: theme, font, colours, window and tab style are all in ~/.wezterm/design.lua (shared with the blank window).
----------------------------------------------------------------------------------------------------
local design = require 'design'
design.apply(config)
local colors = design.colors

-- Behaviour
config.default_prog = {'pwsh.exe', '-NoLogo'}
config.scrollback_lines = 20000 -- AI CLIs print a lot; the default is 3500
config.window_close_confirmation = 'NeverPrompt'
config.status_update_interval = 100 -- ms; the header follows the held modifier keys (see update-status)

-- Named workspaces: Alt+<key>. The color (set in design.lua) is used for the workspace strip (left) and the active tab.
local workspaces = {{
    name = 'HOME',
    label = 'HOME',
    key = '1',
}, {
    name = 'REVIEW',
    label = 'REVIEW',
    key = '2',
}, {
    name = 'MANAGE',
    label = 'MANAGE',
    key = '3',
}, {
    name = 'Monitor',
    label = 'MONITOR',
    key = '4',
}}
for _, w in ipairs(workspaces) do
    w.color = design.workspace_colors[w.name]
end

local open_workspace, close_workspace, quit_all -- defined below, after the workspace builders

-- AI usage limits (Claude / Codex) are written by the Monitor "ai" pane to ~/.wezterm-ai-usage.json and shown in the header.
local usage_file = home .. '/.wezterm-ai-usage.json'
local usage_cache, usage_read_at = nil, 0

local function read_usage()
    local now = os.time()
    if now - usage_read_at < 3 then
        return usage_cache
    end
    usage_read_at = now
    usage_cache = nil
    local f = io.open(usage_file, 'r')
    if f then
        local text = f:read('*a')
        f:close()
        local ok, data = pcall(wezterm.json_parse, text)
        if ok and type(data) == 'table' then
            usage_cache = data
        end
    end
    return usage_cache
end

local function time_left(reset)
    local s = math.floor(tonumber(reset) - os.time())
    if s <= 0 then
        return 'reset'
    end
    local d, h, m = s // 86400, (s % 86400) // 3600, (s % 3600) // 60
    if d > 0 then
        return d .. 'd' .. h .. 'h'
    elseif h > 0 then
        return h .. 'h' .. m .. 'm'
    end
    return m .. 'm'
end

local function fmt_window(w)
    if type(w) ~= 'table' or w.pct == nil then
        return 'n/a'
    end
    if w.reset and tonumber(w.reset) <= os.time() then
        return '0% reset'
    end
    local left = w.reset and (' ' .. time_left(w.reset)) or ''
    return string.format('%.0f%%%s', w.pct, left)
end

-- Ctrl+1 / Ctrl+2 = Page Up / Page Down. On the normal screen WezTerm scrolls its own scrollback; a full-screen
-- program (alt screen: opencode, codex, claude fullscreen, ...) has no scrollback, so it gets the real key instead.
local function page_scroll(key, pages)
    return wezterm.action_callback(function(window, pane)
        if pane:is_alt_screen_active() then
            window:perform_action(act.SendKey {
                key = key
            }, pane)
        else
            window:perform_action(act.ScrollByPage(pages), pane)
        end
    end)
end

-- Process-tree cleanup. A synchronous child process per pane froze the GUI thread when many panes were closed at
-- once, so the PIDs are collected, ONE taskkill runs in the background, and the caller's follow-up (closing the
-- tabs / quitting) runs a moment later: taskkill /T walks the tree it sees when it starts, so the shells must still
-- be alive then.
local function foreground_pid(pane)
    local ok, info = pcall(function()
        return pane:get_foreground_process_info()
    end)
    if ok and info and info.pid then
        return info.pid
    end
    return nil
end

local function kill_trees_then(pids, after)
    if #pids > 0 then
        local args = {'taskkill', '/T', '/F'}
        for _, pid in ipairs(pids) do
            table.insert(args, '/PID')
            table.insert(args, tostring(pid))
        end
        wezterm.background_child_process(args)
    end
    wezterm.time.call_after(0.8, function()
        local ok, err = pcall(after)
        if not ok then
            wezterm.log_error('kill_trees_then follow-up failed: ' .. tostring(err))
        end
    end)
end

-- Close the focused pane: kill its process tree, then close the pane without asking.
local function close_pane(window, pane)
    local pids = {}
    local pid = foreground_pid(pane)
    if pid then
        table.insert(pids, pid)
    end
    local id = pane:pane_id()
    kill_trees_then(pids, function()
        -- If killing the shell already closed the pane, stop: CloseCurrentPane acts on the ACTIVE pane, which by now
        -- would be a neighbour.
        -- mux.get_pane RAISES "pane id N not found" instead of returning nil, hence the pcall.
        local found, still_there = pcall(mux.get_pane, id)
        still_there = found and still_there
        local active = window:active_pane()
        if still_there and active and active:pane_id() == id then
            window:perform_action(act.CloseCurrentPane {
                confirm = false
            }, pane)
        end
    end)
end

local function move_focus(dir)
    return wezterm.action_callback(function(window, pane)
        window:perform_action(act.ActivatePaneDirection(dir), pane)
    end)
end

config.keys = {{
    key = 'd',
    mods = 'ALT',
    action = act.SplitHorizontal {
        domain = 'CurrentPaneDomain'
    }
}, {
    key = 'd',
    mods = 'ALT|SHIFT',
    action = act.SplitVertical {
        domain = 'CurrentPaneDomain'
    }
}, {
    key = 't',
    mods = 'CTRL|SHIFT',
    action = act.SpawnTab 'CurrentPaneDomain'
}, {
    key = 'h',
    mods = 'ALT',
    action = move_focus('Left')
}, {
    key = 'j',
    mods = 'ALT',
    action = move_focus('Down')
}, {
    key = 'k',
    mods = 'ALT',
    action = move_focus('Up')
}, {
    key = 'l',
    mods = 'ALT',
    action = move_focus('Right')
}, {
    key = '1',
    mods = 'CTRL',
    action = page_scroll('PageUp', -1)
}, {
    key = '2',
    mods = 'CTRL',
    action = page_scroll('PageDown', 1)
}, {
    -- Alt+F4 is no longer bound: it is left to Windows (closes this window only). Ctrl+Alt+Q quits everything.
    key = 's',
    mods = 'ALT',
    action = act.SplitVertical {
        domain = 'CurrentPaneDomain'
    }
}, {
    key = 'x',
    mods = 'ALT',
    action = wezterm.action_callback(function(window, pane)
        close_pane(window, pane)
    end)
}, {
    key = 'q',
    mods = 'CTRL|ALT',
    action = wezterm.action_callback(function(window, pane)
        quit_all(window, pane)
    end)
}, {
    key = 'q',
    mods = 'ALT',
    action = wezterm.action_callback(function(window, pane)
        close_workspace(window, pane)
    end)
}, {
    key = 'w',
    mods = 'ALT',
    action = act.ShowLauncherArgs {
        flags = 'FUZZY|WORKSPACES'
    }
}, {
    key = 'p',
    mods = 'CTRL|SHIFT',
    action = wezterm.action.ActivateCommandPalette
}, {
    -- Zoom the focused pane to the whole window; press again to restore.
    key = 'z',
    mods = 'ALT',
    action = act.TogglePaneZoomState
}, {
    -- Rename the current tab.
    key = 'r',
    mods = 'ALT',
    action = act.PromptInputLine {
        description = 'Tab title',
        action = wezterm.action_callback(function(window, pane, line)
            if line and line ~= '' then
                window:active_tab():set_title(line)
            end
        end)
    }
}, {
    -- Back to the workspace you were in before; press again to return (see update-status).
    key = '`',
    mods = 'ALT',
    action = wezterm.action_callback(function(window, pane)
        local name = wezterm.GLOBAL.previous_workspace
        if name and name ~= window:active_workspace() then
            open_workspace(name, window, pane)
        end
    end)
}}

----------------------------------------------------------------------------------------------------
-- Company workspaces: HOME, REVIEW, MANAGE (Alt+1..3) and Monitor (Alt+4).
-- Panes run long-lived commands. "Watch" panes re-run a script every few seconds, colour its output and carry the pane
-- user var role=watch, which marks them view-only (no focus, no "unseen output" dot).
----------------------------------------------------------------------------------------------------
local function ps(command)
    return {'pwsh.exe', '-NoLogo', '-NoExit', '-Command', command}
end

-- Lines are coloured with ANSI after truncation. Rules are {regex, SGR code}, applied in order (case-insensitive), so a
-- rule that depends on the start of the line goes before rules that change it.
-- link_rules are {regex, url} pairs: the text matched by the regex becomes a clickable hyperlink (OSC 8) to url, where {n}
-- is replaced by the first number inside the matched text and {m} by the whole matched text. Links are added after colouring and after the line has been
-- cut to the pane width, so they never change the layout. The colour rules run first, so the regex must allow a colour
-- code (ESC [ ... m) at the start of the line and right after the text.
-- row_rules are {regex, sgr} pairs tested on the plain line (before colouring): a matching line gets the background sgr
-- (for example '48;2;34;58;66') over its whole width, and keeps the colours the other rules gave to its parts.
local function watch(command, secs, extra_rules, link_rules, row_rules)
    secs = secs or 5
    local rules = {}
    for _, r in ipairs(extra_rules or {}) do
        table.insert(rules, ("@('%s','%s')"):format(r[1]:gsub("'", "''"), r[2]))
    end
    local rowrules = {}
    for _, r in ipairs(row_rules or {}) do
        table.insert(rowrules, ("@('%s','%s')"):format(r[1]:gsub("'", "''"), r[2]))
    end
    local links = {}
    for _, r in ipairs(link_rules or {}) do
        table.insert(links, ("@('%s','%s')"):format(r[1]:gsub("'", "''"), r[2]:gsub("'", "''")))
    end
    -- role=watch is sent as an OSC 1337 user var (base64 'watch'): window titles do not reach WezTerm through ConPTY.
    -- UTF-8 output: the console code page of a new pane is the OEM one, which turns accented letters into '?'.
    -- No flicker: the command runs first, then one frame is written over the old one; the screen is only cleared when the
    -- pane is resized. A new pane starts at a default size and is resized later, so wait for the size to settle.
    return ps(([=[[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
$e = [char]27; [Console]::Write("$e]1337;SetUserVar=role=d2F0Y2g=$e\")
$rules = @(%s)
$links = @(%s)
if ($links.Count -gt 0 -and $links[0] -is [string]) { $links = ,$links }  # a single rule is flattened by @(): keep it a pair
$rowrules = @(%s)
if ($rowrules.Count -gt 0 -and $rowrules[0] -is [string]) { $rowrules = ,$rowrules }
Start-Sleep -Milliseconds 1500
[Console]::Write("$e[2J$e[H$e[?25l"); $size = ''
try { while ($true) {
  $w = $Host.UI.RawUI.WindowSize.Width; $h = $Host.UI.RawUI.WindowSize.Height
  $lines = @(& { %s } 2>&1 | Out-String -Width ($w - 1) -Stream | Where-Object { $_.Trim() -ne '' } | Select-Object -First ($h - 3 - [int][bool]$note))
  $sb = [System.Text.StringBuilder]::new()
  if ($size -ne "$w x $h") { $size = "$w x $h"; [void]$sb.Append("$e[2J") }
  [void]$sb.Append("$e[H")
  if ($note) {
    $n = [string][char]0x258E + ' ' + $note
    if ($n.Length -ge $w) { $n = $n.Substring(0, $w - 2) + '>' }
    [void]$sb.Append("$e[3;36m$n$e[0m$e[K`r`n")
  }
  foreach ($l in $lines) {
    if ($l.Length -ge $w) { $l = $l.Substring(0, $w - 2) + '>' }
    $tint = ''
    foreach ($hr in $rowrules) { if ($l -match $hr[0]) { $tint = $hr[1]; break } }
    foreach ($r in $rules) {
      $code = $r[1]
      $l = [regex]::Replace($l, $r[0], [System.Text.RegularExpressions.MatchEvaluator]{ param($m) "$e[${code}m$($m.Value)$e[0m" }, 'IgnoreCase')
    }
    foreach ($k in $links) {
      $url = $k[1]
      $l = [regex]::Replace($l, $k[0], [System.Text.RegularExpressions.MatchEvaluator]{ param($m) $num = [regex]::Match($m.Value, '\d+').Value; "$e]8;;" + $url.Replace('{n}', $num).Replace('{m}', $m.Value) + "$e\" + $m.Value + "$e]8;;$e\" }, 'IgnoreCase')
    }
    # A highlighted row: set its background again after every colour reset, and let ESC[K paint it to the end of the line.
    $tail = ''
    if ($tint) { $l = "$e[${tint}m" + $l.Replace("$e[0m", "$e[0m$e[${tint}m"); $tail = "$e[0m" }
    [void]$sb.Append($l).Append("$e[K$tail`r`n")
  }
  [void]$sb.Append("$e[90m-- " + (Get-Date -Format HH:mm:ss) + " (every %ds)$e[0m$e[K`r`n$e[J")
  [Console]::Write($sb.ToString())
  $until = (Get-Date).AddSeconds(%d)
  while ((Get-Date) -lt $until) {
    Start-Sleep -Milliseconds 400
    # F5 (sent by the WezTerm key binding) = refresh now: any key waiting in the console ends the wait.
    try { if ([Console]::KeyAvailable) { while ([Console]::KeyAvailable) { [void][Console]::ReadKey($true) }; break } } catch { }
    if ($Host.UI.RawUI.WindowSize.Width -ne $w -or $Host.UI.RawUI.WindowSize.Height -ne $h) { break }
  }
} } finally { [Console]::Write("$e[?25h"); Write-Host 'watch stopped. Alt+X closes this pane, Alt+Q closes the workspace.' -ForegroundColor DarkGray }]=]):format(
        table.concat(rules, ','), table.concat(links, ','), table.concat(rowrules, ','), command, secs, secs))
end

-- One-line note at the top of a watch pane (cyan italic) saying what it shows. Mutates and returns the args table.
local function noted(text, args)
    args[5] = ("$note = '%s'; "):format((text:gsub("'", "''"))) .. args[5]
    return args
end

local function pane_script(name, extra)
    return ("& '%s/%s.ps1' %s"):format(panes_dir, name, extra or '')
end
local function root_arg()
    return ("-Root '%s'"):format(company_root)
end

local claude_plain = ps('claude')
local shell = {'pwsh.exe', '-NoLogo'}

-- Repos: branch, uncommitted changes, ahead/behind of each main checkout, number of task worktrees.
local repos_status = noted('Repo chính: nhánh, thay đổi chưa commit, ahead/behind so với upstream, số worktree task',
    watch(pane_script('repos-status', root_arg()), 20, {
        {'^REPO.*$', '90'},
        {'^(Membership|Stock|Ticketing)(?=\\s)', '1;36'},
        {'[1-9]\\d* dirty', '1;33'},
        {'\\b0 dirty', '90'},
        {'(?<=\\s)\\+[1-9]\\d*(?=\\s)', '1;32'},
        {'(?<=\\s)-[1-9]\\d*(?=\\s)', '33'},
        {'not found.*$', '1;31'},
    }))
-- Background of the rows that are yours (your Jira issues, your pull requests): a teal tint, readable under every text colour.
local mine_bg = '48;2;29;62;72'

-- Open Bitbucket pull requests: yours first, then the ones that ask for your review.
local bb_prs = noted('PR đang mở trên Bitbucket: của bạn (mine) và cần bạn review (review me); CMT = số comment, OK = số approve. Gom nhóm theo người. Ctrl+Alt+F rồi 1-4 = lọc theo cột, 5 = bật/tắt gom nhóm, 0 = bỏ lọc',
    watch(pane_script('bb-prs'), 60, {
        {'^OPEN PULL REQUESTS.*$', '1;36'},
        {'^FILTER: none.*$', '90'},
        {'^FILTER: .*$', '1;95'},
        {'^PR .*$', '90'},
        {'^  PR .*$', '90'},
        -- Author group header: starts at column 0 and ends with the PR count; the header of your own group has [you].
        {'^\\S.* \\[you\\] \\(\\d+\\)$', '1;32'},
        {'^(?!#|failed|Not configured)\\S.* \\(\\d+\\)$', '1;36'},
        -- STATUS column (starts with a bullet, so titles with the same words are not coloured)
        {'\226\151\143 (draft|no reviewer)', '90'},
        {'\226\151\143 changes', '1;31'},
        {'\226\151\143 approved', '1;32'},
        {'\226\151\143 in review', '1;33'},
        {'^#\\d+', '1;93'},
        {'^  #\\d+', '1;93'},
        {'\\bmine\\b', '1;32'},
        {'\\breview me\\b', '1;33'},
        {'\\[draft\\]', '90'},
        {'^failed .*$', '1;31'},
        {'^(Not configured.*|  BB_.*)$', '1;33'},
    }, {
        -- The PR number (#123) links to the pull request on Bitbucket; the repo name next to it picks the repository.
        {'(?<=^(?:\\x1b\\[[0-9;]*m)?\\s*)#\\d+(?=(?:\\x1b\\[[0-9;]*m)*\\s+Membership\\b)',
            'https://bitbucket.org/ecrsolutions/ecr-your-membership-api/pull-requests/{n}'},
        {'(?<=^(?:\\x1b\\[[0-9;]*m)?\\s*)#\\d+(?=(?:\\x1b\\[[0-9;]*m)*\\s+Stock/Tick\\.)',
            'https://bitbucket.org/ecrsolutions/ecr-your-stock/pull-requests/{n}'},
    }, {
        {'^\\s*#\\d+\\s+\\S+\\s+mine\\b', mine_bg}, -- your pull requests: the WHO column says mine
        {'^\\S.* \\[you\\] \\(\\d+\\)$', mine_bg}, -- your author header in the grouped view
    }))
-- Jira task keys (YS-12552) link to <site>/browse/<key>. Only the FIRST key of a line is linked (the task itself): the
-- lookbehind refuses a key that has another key before it, so keys quoted inside a title stay plain text.
local jira_site = (os.getenv('JIRA_BASE_URL') or 'https://ecrsolutions.atlassian.net'):gsub('/+$', '')
-- The key must not start right after "ESC [ digits": the 'm' that ends a colour code is a letter for a case-insensitive regex.
local jira_key = '(?<!\\x1b\\[[0-9;]*)[A-Z][A-Z0-9]*-\\d+'
local jira_links = {
    {'(?<=^(?:(?!' .. jira_key .. ').)*)' .. jira_key .. '(?=(?:\\x1b\\[[0-9;]*m)*\\s)', jira_site .. '/browse/{m}'},
}
-- Jira issues assigned to you (needs JIRA_BASE_URL, JIRA_EMAIL and JIRA_API_TOKEN).
local jira_mine = noted('Jira: task chưa Done của bạn (ME) và của đội trong jira-team.txt (BE/FE/BOSS). Click mã task để mở trên Jira',
    watch(pane_script('jira-mine'), 120, {
        {'^(ASSIGNED TO ME|OPEN TASKS).*$', '1;36'},
        {'^No open task.*$', '90'},
        {'^  KEY .*$', '90'},
        -- ROLE column (starts with a bullet, so titles that begin with "BE -" are not coloured)
        {'\226\151\143 ME\\b', '1;32'},
        {'\226\151\143 BOSS\\b', '1;31'},
        {'\226\151\143 BE\\b', '36'},
        {'\226\151\143 FE\\b', '35'},
        -- Status group headers (specific statuses first; a header starts at column 0, issue lines are indented).
        {'^IN PROGRESS \\(\\d+\\)$', '1;33'},
        {'^(CODE REVIEW|IN REVIEW|REVIEW) \\(\\d+\\)$', '1;35'},
        {'^(TESTING|QA|UAT) \\(\\d+\\)$', '1;34'},
        {'^(DEPLOYING|READY FOR DEPLOY) \\(\\d+\\)$', '1;32'},
        {'^(BLOCKED|ON HOLD) \\(\\d+\\)$', '1;31'},
        {'^(TO DO|OPEN|BACKLOG) \\(\\d+\\)$', '90'},
        {'^[A-Z][A-Z0-9 ]*[A-Z0-9] \\(\\d+\\)$', '1;36'},
        {'^  [A-Z][A-Z0-9]*-\\d+', '1;93'},
        {'\\b(Highest|High|Blocker|Critical)\\b', '1;31'},
        {'\\bMedium\\b', '33'},
        {'^Not configured.*$', '1;33'},
        {'^  JIRA_.*$', '1;33'},
        {'^Jira request failed.*$', '1;31'},
    }, jira_links, {
        {'\\u25CF ME\\b', mine_bg}, -- your issues: the ROLE column says ME
    }))
-- Task worktrees ahead of their integration branch, or with recent uncommitted changes.
local review_queue = noted('Hàng đợi review: nhánh task có commit mới so với nhánh nền của repo (dev...), hoặc có thay đổi chưa commit',
    watch(pane_script('review-queue', root_arg()), 60, {
        {'^REPO.*$', '90'},
        {'^(Membership|Stock|Ticketing)(?=\\s)', '1;36'},
        {'[1-9]\\d* dirty', '1;33'},
        {'\\b0 dirty', '90'},
        {'\\blarge\\b', '1;31'},
        {'\\d+ files', '36'},
        {'\\d+ (minute|hour|day|week|month|year)s? ago', '36'},
        {'^\\d+ branch\\(es\\) to review.*$', '1;33'},
        {'^Nothing to review.*$', '1;32'},
        {'^\\(\\d+ old worktree.*$', '90'},
    }))
-- Which Jira tasks had log entries lately (documentation/jira-tasks/*/*/log.md).
local jira_activity = noted('Task Jira được ghi log gần đây (mục log mới nhất của từng task). Click mã task để mở trên Jira',
    watch(pane_script('jira-activity', root_arg()), 60, {
        {'^today', '1;32'},
        {'^this week', '36'},
        {'^older', '90'},
        {'(?<=\\s)[A-Z][A-Z0-9]*-\\d+(?=\\s)', '1;93'},
    }, jira_links))
local git_log = noted('Lịch sử commit của Membership (mọi nhánh). Vàng = sha, cyan = nhánh/tag',
    watch(("git -C '%s/Membership' log --graph --decorate --oneline --all -25"):format(company_root), 15, {
        {'(?<=^[*|\\\\/ _]*)[0-9a-f]{7,}', '33'},
        {'\\([^)]*\\)', '1;36'},
        {'^[*|\\\\/ _]+', '1;35'},
    }))

-- A pane node is {args = <command>, right = {size = n, node = <pane node>}, bottom = {size = n, node = <pane node>}}.
-- `size` is the share given to the NEW pane. The root pane is split to the right first, then downwards.
local layouts = {
    HOME = {
        cwd = company_root,
        tabs = {{
            title = 'Home',
            -- Jira takes the whole left column (about 40 rows: yours and the team's issues); on the right, the small repos
            -- status over the pull requests.
            root = {
                args = jira_mine,
                right = {size = 0.5, node = {
                    args = repos_status,
                    bottom = {size = 0.82, node = {args = bb_prs}},
                }},
            },
        }},
    },
    REVIEW = {
        cwd = company_root,
        tabs = {{
            title = 'Review',
            root = {args = claude_plain, right = {size = 0.55, node = {args = review_queue}}},
        }, {
            title = 'Shell',
            root = {args = shell},
        }},
    },
    MANAGE = {
        cwd = company_root,
        tabs = {{
            title = 'Activity',
            root = {
                args = git_log,
                right = {size = 0.5, node = {args = jira_activity, bottom = {size = 0.4, node = {args = shell}}}},
            },
        }, {
            title = 'Claude',
            root = {args = claude_plain},
        }},
    },
}

local function populate(pane, node, cwd)
    for _, side in ipairs {{'right', 'Right'}, {'bottom', 'Bottom'}} do
        local child = node[side[1]]
        if child then
            local new_pane = pane:split {
                direction = side[2],
                size = child.size,
                cwd = cwd,
                args = child.node.args,
            }
            populate(new_pane, child.node, cwd)
        end
    end
end

local function build_workspace(name)
    local layout = layouts[name]
    local window, first_tab
    for ti, spec in ipairs(layout.tabs) do
        local params = {cwd = layout.cwd, args = spec.root.args}
        local tab, pane
        if ti == 1 then
            params.workspace = name
            tab, pane, window = mux.spawn_window(params)
            first_tab = tab
        else
            tab, pane = window:spawn_tab(params)
        end
        tab:set_title(spec.title)
        populate(pane, spec.root, layout.cwd)
    end
    first_tab:activate()
    return window
end

-- Each workspace is built on demand (see open_workspace); only DEFAULT_WORKSPACE is built at startup.
local DEFAULT_WORKSPACE = 'REVIEW'

local function monitor_args(mode)
    return {'pwsh.exe', '-NoLogo', '-NoProfile', '-File', home .. '/.wezterm-monitor.ps1', '-Mode', mode}
end

local builders = {}

for name in pairs(layouts) do
    builders[name] = function()
        return build_workspace(name)
    end
end

-- 3 panes: system (left), AI usage limits (top right), top processes (bottom right)
builders['Monitor'] = function()
    local tab, pane, window = mux.spawn_window {
        workspace = 'Monitor',
        cwd = home,
        args = monitor_args('system')
    }
    tab:set_title('Monitor')
    local ai_pane = pane:split{
        direction = 'Right',
        size = 0.55,
        args = monitor_args('ai')
    }
    ai_pane:split{
        direction = 'Bottom',
        size = 0.5,
        args = monitor_args('procs')
    }
    -- Bottom-left: clock + growing ASCII bonsai.
    pane:split{
        direction = 'Bottom',
        size = 0.68, -- the clock/bonsai scene needs height: it gets most of the left column
        args = {'pwsh.exe', '-NoLogo', '-NoProfile', '-File', home .. '/.wezterm-clock.ps1'}
    }
    return window
end

open_workspace = function(name, window, pane)
    local ok, err = pcall(function()
        local exists = false
        for _, n in ipairs(mux.get_workspace_names()) do
            if n == name then
                exists = true
            end
        end
        if not exists then
            -- Named workspaces have their own layout; any other name (Alt+5..9) is a plain one-shell workspace.
            local build = builders[name] or function()
                mux.spawn_window {
                    workspace = name,
                    cwd = company_root
                }
            end
            build()
        end
        window:perform_action(act.SwitchToWorkspace {
            name = name
        }, pane)
    end)
    if not ok then
        -- Make the failure visible instead of the key silently doing nothing.
        wezterm.log_error('open_workspace(' .. name .. ') failed: ' .. tostring(err))
        window:toast_notification('WezTerm', 'Opening "' .. name .. '" failed: ' .. tostring(err), nil, 8000)
    end
end

-- Foreground PIDs of every pane of the given tabs; closing a tab alone can leave child processes such as
-- claude / codex / opencode running on Windows, so their trees are killed first (see kill_trees_then).
local function collect_pids(tabs)
    local pids = {}
    for _, t in ipairs(tabs) do
        for _, p in ipairs(t:panes()) do
            local pid = foreground_pid(p)
            if pid then
                table.insert(pids, pid)
            end
        end
    end
    return pids
end

-- Quit WezTerm for good: kill the process trees of EVERY workspace, not just the one being viewed.
-- Closing only the GUI window leaves the other workspaces' panes running in a window-less wezterm-gui.
quit_all = function(window, pane)
    local tabs = {}
    for _, w in ipairs(mux.all_windows()) do
        for _, t in ipairs(w:tabs()) do
            table.insert(tabs, t)
        end
    end
    kill_trees_then(collect_pids(tabs), function()
        window:perform_action(act.QuitApplication, pane)
    end)
end

-- Alt+1 .. Alt+4 open (or switch to) the named workspaces; Alt+5 .. Alt+9 the plain ones "WS 5" .. "WS 9".
for _, w in ipairs(workspaces) do
    table.insert(config.keys, {
        key = w.key,
        mods = 'ALT',
        action = wezterm.action_callback(function(window, pane)
            open_workspace(w.name, window, pane)
        end)
    })
end
for n = 5, 9 do
    table.insert(config.keys, {
        key = tostring(n),
        mods = 'ALT',
        action = wezterm.action_callback(function(window, pane)
            open_workspace('WS ' .. n, window, pane)
        end)
    })
end

-- Ctrl+Alt+1 .. Ctrl+Alt+4 jump to tab 1 .. 4 of the current workspace. A tab that does not exist yet is created
-- (together with any missing tab before it, so the key number always matches the tab position).
for n = 1, 4 do
    table.insert(config.keys, {
        key = tostring(n),
        mods = 'CTRL|ALT',
        action = wezterm.action_callback(function(window, pane)
            local mw = window:mux_window()
            local count = #mw:tabs()
            if count >= n then
                window:perform_action(act.ActivateTab(n - 1), pane)
            else
                -- Each new tab becomes the active one, so the last one created is tab n.
                for _ = count + 1, n do
                    window:perform_action(act.SpawnTab 'CurrentPaneDomain', pane)
                end
            end
        end)
    })
end

-- Close every tab (and so every pane) of the workspace being viewed, without confirmation.
-- Closing the only open workspace would quit WezTerm, so that case is refused.
close_workspace = function(window, pane)
    local name = window:active_workspace()
    if #mux.get_workspace_names() <= 1 then
        window:toast_notification('WezTerm', 'Workspace "' .. name .. '" is the only one open; not closing it.', nil, 4000)
        return
    end
    local tabs = {}
    for _, w in ipairs(mux.all_windows()) do
        if w:get_workspace() == name then
            for _, t in ipairs(w:tabs()) do
                table.insert(tabs, t)
            end
        end
    end
    kill_trees_then(collect_pids(tabs), function()
        -- Killing the trees may already have closed some tabs, so every step is guarded.
        for _, t in ipairs(tabs) do
            pcall(function()
                t:activate()
                window:perform_action(act.CloseCurrentTab {
                    confirm = false
                }, t:active_pane())
            end)
        end
    end)
end

----------------------------------------------------------------------------------------------------
-- Startup question: the full workspaces, or a separate blank WezTerm (~/.wezterm-blank.lua).
----------------------------------------------------------------------------------------------------
-- A launch without arguments always starts its own process, so the question also appears when another WezTerm is
-- already open (otherwise WezTerm only adds a window to the running process and gui-startup does not run).
config.default_gui_startup_args = {'start', '--always-new-process'}

-- Nothing is loaded while the question is shown: no shell, profile, workspace, tab bar or header. A pane must run
-- some process, so it runs an idle cmd that ends on the first key it receives, which closes the pane.
local ASK_WORKSPACE = 'START'
local ask_args = {'cmd.exe', '/d', '/c', 'pause>nul'}
local blank_config = home .. '/.wezterm-blank.lua'

local function close_ask_pane(pane)
    pane:send_text('\r')
end

local function start_full(window, pane)
    window:set_config_overrides({}) -- the tab bar comes back
    window:maximize()
    open_workspace(DEFAULT_WORKSPACE, window, pane)
    for _, n in ipairs(mux.get_workspace_names()) do
        if n == DEFAULT_WORKSPACE then
            close_ask_pane(pane)
            return
        end
    end
end

local function start_blank(window, pane)
    local ok, err = pcall(wezterm.background_child_process, {
        wezterm.executable_dir .. '\\wezterm-gui.exe', '--config-file', blank_config,
        'start', '--always-new-process',
    })
    if not ok then
        window:toast_notification('WezTerm', 'Opening the blank WezTerm failed: ' .. tostring(err), nil, 8000)
        return
    end
    -- Closing the only pane closes this window and ends this process on its own. Do not use quit_all here: when it
    -- was tried, the new blank process did not stay open.
    wezterm.time.call_after(1.0, function()
        close_ask_pane(pane)
    end)
end

-- Called from update-status, the first place where the startup window exists. Esc closes WezTerm.
local function ask_startup(window, pane)
    if wezterm.GLOBAL.ask_pane ~= pane:pane_id() then
        return
    end
    wezterm.GLOBAL.ask_pane = false -- ask once
    window:set_config_overrides({enable_tab_bar = false})
    window:perform_action(act.InputSelector {
        title = 'Mở WezTerm',
        choices = {
            {id = 'full', label = 'Full workspace (HOME, REVIEW, MANAGE, Monitor)'},
            {id = 'blank', label = 'WezTerm trắng (cửa sổ riêng, không workspace)'},
        },
        action = wezterm.action_callback(function(win, p, id)
            if id == 'full' then
                start_full(win, p)
            elseif id == 'blank' then
                start_blank(win, p)
            else
                close_ask_pane(p) -- Esc
            end
        end),
    }, pane)
end

wezterm.on('gui-startup', function(cmd)
    local _, pane = mux.spawn_window {
        workspace = ASK_WORKSPACE,
        cwd = home,
        args = ask_args,
        width = 80, -- a small window for the question; "full" maximizes it
        height = 8,
    }
    mux.set_active_workspace(ASK_WORKSPACE)
    wezterm.GLOBAL.ask_pane = pane:pane_id()
end)

-- Right status bar (header): shows only the shortcuts that use the modifier keys currently held down.
-- With no modifier held it shows the workspace and AI limits instead.
local function seg(color, text)
    return {
        Foreground = {
            Color = color
        }
    }, {
        Text = text
    }
end

-- mods: modifiers the shortcut needs; shown while all held modifiers are among them.
local shortcuts = {{
    mods = {'ALT'},
    keys = '1/2/3/4',
    label = 'Home/Review/Manage/Monitor',
    color = '#f9e2af'
}, {
    mods = {'ALT'},
    keys = '5-9',
    label = 'New workspace',
    color = '#f9e2af'
}, {
    mods = {'ALT'},
    keys = 'W',
    label = 'List',
    color = '#89b4fa'
}, {
    mods = {'ALT'},
    keys = 'Q',
    label = 'Close workspace',
    color = '#f38ba8'
}, {
    mods = {'ALT'},
    keys = 'D',
    label = 'Split right',
    color = '#a6e3a1'
}, {
    mods = {'ALT'},
    keys = 'S',
    label = 'Split down',
    color = '#a6e3a1'
}, {
    mods = {'ALT'},
    keys = 'X',
    label = 'Close pane',
    color = '#f38ba8'
}, {
    mods = {'ALT'},
    keys = 'H/J/K/L',
    label = 'Move',
    color = '#cba6f7'
}, {
    mods = {'ALT'},
    keys = 'Z',
    label = 'Zoom pane',
    color = '#cba6f7'
}, {
    mods = {'ALT'},
    keys = 'R',
    label = 'Rename tab',
    color = '#f9e2af'
}, {
    mods = {'ALT'},
    keys = '`',
    label = 'Previous workspace',
    color = '#89b4fa'
}, {
    mods = {'CTRL', 'SHIFT'},
    keys = 'T',
    label = 'New tab',
    color = '#f9e2af'
}, {
    mods = {'CTRL'},
    keys = '1/2',
    label = 'Scroll up/down',
    color = '#cba6f7'
}, {
    mods = {'CTRL', 'ALT'},
    keys = 'Q',
    label = 'Quit all',
    color = '#f38ba8'
}, {
    mods = {'CTRL', 'ALT'},
    keys = '1-4',
    label = 'Go to tab (new if missing)',
    color = '#89b4fa'
}, {
    mods = {'CTRL', 'ALT'},
    keys = 'F',
    label = 'Filter PRs by column (then 1-4, 5 group, 0)',
    color = '#a6e3a1'
}}

-- Reduce the modifier string to CTRL / ALT / SHIFT / SUPER. Side-specific names (LEFT_CTRL, RIGHT_ALT, ...) fold
-- into the plain modifier; any other flag in the string is ignored.
local mod_names = {
    CTRL = 'CTRL',
    CONTROL = 'CTRL',
    ALT = 'ALT',
    OPT = 'ALT',
    META = 'ALT',
    SHIFT = 'SHIFT',
    SUPER = 'SUPER',
    WIN = 'SUPER',
    CMD = 'SUPER'
}

local function mod_set(s)
    local set = {}
    for m in (s or ''):gmatch('[A-Z]+') do
        local plain = mod_names[m] or mod_names[(m:gsub('^LEFT_', ''):gsub('^RIGHT_', ''))]
        if plain then
            set[plain] = true
        end
    end
    return set
end

-- True if every held modifier is among the shortcut's own modifiers.
local function relevant(sc, held)
    local own = {}
    for _, m in ipairs(sc.mods) do
        own[m] = true
    end
    for m in pairs(held) do
        if not own[m] then
            return false
        end
    end
    return true
end

-- Repo @ branch and PROD marker for the right status. Reads .git files directly (no process spawn).
local function cwd_path(pane)
    local ok, url = pcall(pane.get_current_working_dir, pane) -- the pane may have just been closed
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

-- Walks up from path looking for a git dir; returns repo name and branch. Handles linked worktrees, where `.git`
-- is a file holding `gitdir: <path>`.
local function git_info(path)
    local dir = path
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
            return dir:match('([^/\\]+)$'), branch_of(head)
        end
        local parent = dir:match('^(.*)[/\\][^/\\]+$')
        if parent == dir then
            break
        end
        dir = parent
    end
    return nil, nil
end

-- Whole-word match (prod, production): `product` / `reproduce` do not trigger, `compose.prod.yml` does.
local function looks_like_prod(text)
    text = (text or ''):lower()
    return text:find('%f[%w]prod%f[%W]') ~= nil or text:find('%f[%w]production%f[%W]') ~= nil
end

-- update-status runs every 100 ms; the context only changes slowly, so it is recomputed at most once a second per pane.
local ctx_cache = {pane = nil, at = 0, label = '', prod = false}
local function pane_context(pane)
    local id, now = pane:pane_id(), os.time()
    if ctx_cache.pane == id and now - ctx_cache.at < 1 then
        return ctx_cache.label, ctx_cache.prod
    end
    local path = cwd_path(pane)
    local repo_name, branch
    if path then
        repo_name, branch = git_info(path)
    end
    local label = repo_name and (repo_name .. ' @ ' .. branch) or (path and path:match('([^/\\]+)$')) or ''
    local vars_ok, vars = pcall(function()
        return pane:get_user_vars()
    end)
    local is_prod = (vars_ok and type(vars) == 'table' and vars.role == 'prod') or (path ~= nil and looks_like_prod(path))
        or looks_like_prod(select(2, pcall(pane.get_title, pane)))
    ctx_cache = {pane = id, at = now, label = label, prod = is_prod}
    return label, is_prod
end

-- Toast when a pane that is not in front rings the bell (claude can ring it when it needs you).
wezterm.on('bell', function(window, pane)
    if pane:pane_id() ~= window:active_pane():pane_id() or not window:is_focused() then
        window:toast_notification('WezTerm', 'Needs attention: ' .. (pane:get_title() or 'pane'), nil, 4000)
    end
end)

-- View-only panes (watch panes) carry the user var role=watch or role=view. WezTerm cannot make a pane unfocusable, so when
-- one becomes active (click or Alt+H/J/K/L) focus goes back to the last interactive pane of that tab. A tab made only of
-- view-only panes keeps focus where it is. Scrolling with the mouse wheel over them still works.
local view_only_roles = {watch = true, view = true}
local last_interactive = {} -- tab id -> pane id

local function is_view_only(pane)
    local ok, vars = pcall(function()
        return pane:get_user_vars()
    end)
    return ok and type(vars) == 'table' and view_only_roles[vars.role] == true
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

-- F5 refreshes every watch pane of the current workspace now; Shift+F5 does it for all workspaces. The pane gets an F5
-- key press, which its loop treats as "redraw now"; at a plain shell prompt (a watch pane that was stopped) F5 does nothing.
local function refresh_watch_panes(all_workspaces)
    return wezterm.action_callback(function(window, pane)
        local active = window:active_workspace()
        for _, w in ipairs(mux.all_windows()) do
            if all_workspaces or w:get_workspace() == active then
                for _, tab in ipairs(w:tabs()) do
                    for _, p in ipairs(tab:panes()) do
                        if is_view_only(p) then
                            p:send_text('\27[15~')
                        end
                    end
                end
            end
        end
    end)
end
table.insert(config.keys, {key = 'F5', action = refresh_watch_panes(false)})
table.insert(config.keys, {key = 'F5', mods = 'SHIFT', action = refresh_watch_panes(true)})

-- Ctrl+Alt+F: filter mode for the pull requests pane (a view-only pane cannot take keys itself). In this mode 1..4 change the
-- filter of column REPO / WHO / AUTHOR / STATUS (each press moves to the next value, then back to "all"), 0 clears all
-- filters, Esc or any other key leaves the mode. A press writes the digit into a small command file that bb-prs.ps1 consumes
-- on its next run, then every watch pane of the workspace is refreshed so the table updates at once.
local function bb_command(digit)
    return wezterm.action_callback(function(window, pane)
        pcall(function()
            local f = assert(io.open((panes_dir:gsub('/', '\\')) .. '\\state\\bb-cmd.txt', 'wb'))
            f:write(digit)
            f:close()
        end)
        window:perform_action(refresh_watch_panes(false), pane)
    end)
end
config.key_tables = config.key_tables or {}
config.key_tables.bb_filter = {
    {key = '1', action = bb_command('1')},
    {key = '2', action = bb_command('2')},
    {key = '3', action = bb_command('3')},
    {key = '4', action = bb_command('4')},
    {key = '5', action = bb_command('5')},
    {key = '0', action = bb_command('0')},
    {key = 'Escape', action = 'PopKeyTable'},
    {key = 'Enter', action = 'PopKeyTable'},
}
table.insert(config.keys, {
    key = 'F',
    mods = 'CTRL|ALT',
    action = act.ActivateKeyTable {name = 'bb_filter', one_shot = false, until_unknown = true, timeout_milliseconds = 30000},
})

local current_workspace = nil -- the workspace seen on the last tick; used to remember the previous one (Alt+`)
wezterm.on('update-status', function(window, pane)
    local asked, ask_err = pcall(ask_startup, window, pane)
    if not asked then
        wezterm.log_error('ask_startup failed: ' .. tostring(ask_err))
    end
    if window:active_workspace() == ASK_WORKSPACE then
        return -- the startup question has no header, and reads nothing
    end
    pcall(bounce_off_view_only, pane)
    -- This handler runs every 100 ms so the bar reacts quickly to modifiers.
    local raw = window:keyboard_modifiers()
    local held = mod_set(raw)
    local items = {}
    local function add(color, text)
        local a, b = seg(color, text)
        table.insert(items, a)
        table.insert(items, b)
    end

    -- Left: workspace strip, the active one in its own color. "..." = not opened yet (Alt+<key> builds it).
    local active = window:active_workspace()
    if active ~= current_workspace then
        if current_workspace then
            wezterm.GLOBAL.previous_workspace = current_workspace -- survives config reloads
        end
        current_workspace = active
    end
    local open, known = {}, {}
    for _, n in ipairs(mux.get_workspace_names()) do
        open[n] = true
    end
    local left = {}
    local function strip(name, key, label, color)
        if name == active then
            table.insert(left, {Background = {Color = color}})
            table.insert(left, {Foreground = {Color = colors.base}})
        else
            table.insert(left, {Background = {Color = colors.surface}})
            table.insert(left, {Foreground = {Color = colors.subtle}})
        end
        table.insert(left, {Text = (' Alt+%s %s%s '):format(key, label, open[name] and '' or ' ...')})
    end
    for _, w in ipairs(workspaces) do
        known[w.name] = true
        strip(w.name, w.key, w.label, w.color)
    end
    if not known[active] then
        -- A plain workspace ("WS 4" .. "WS 9") is shown while it is the active one.
        strip(active, active:match('(%d+)$') or '?', active:upper(), colors.neutral)
    end
    table.insert(left, {Background = {Color = colors.base}})
    table.insert(left, {Text = ' '})
    window:set_left_status(wezterm.format(left))

    local block = nil -- repo @ branch, the last (rightmost) item
    if next(held) == nil then
        -- Nothing held: AI limits and the hint, then repo @ branch. Holding CTRL/ALT shows shortcuts instead.
        local okC, ctx_label, is_prod = pcall(pane_context, pane)
        if okC and (is_prod or ctx_label ~= '') then
            block = {
                {Background = {Color = is_prod and colors.red or colors.surface}},
                {Foreground = {Color = is_prod and colors.base or colors.text}},
                {Text = ' ' .. (is_prod and 'PROD ' or '') .. ctx_label .. ' '},
            }
        end
        local okU, u = pcall(read_usage)
        if okU and u then
            if type(u.claude) == 'table' then
                add('#cba6f7', '| Claude ' .. fmt_window(u.claude.session) .. ' wk ' .. fmt_window(u.claude.week) .. ' ')
            end
            if type(u.codex) == 'table' then
                add('#89dceb', '| Codex 5h ' .. fmt_window(u.codex.h5) .. ' wk ' .. fmt_window(u.codex.week) .. ' ')
            end
        else
            add(colors.subtle, '| AI limits: open Monitor (Alt+4) ')
        end
        if window:active_key_table() == 'bb_filter' then
            add('#a6e3a1', '| FILTER PRs: 1 REPO  2 WHO  3 AUTHOR  4 STATUS  5 group on/off  0 clear  Esc exit ')
        else
            add(colors.subtle, '| F5 refresh panes | Hold CTRL or ALT to see shortcuts ')
        end
    else
        local parts = {}
        for _, m in ipairs({'CTRL', 'ALT', 'SHIFT', 'SUPER'}) do
            if held[m] then
                table.insert(parts, m)
            end
        end
        add('#cdd6f4', ' ' .. table.concat(parts, '+') .. ' | ')
        local shown = 0
        for _, sc in ipairs(shortcuts) do
            if relevant(sc, held) then
                shown = shown + 1
                add(sc.color, table.concat(sc.mods, '+') .. '+' .. sc.keys .. ' ')
                add('#a6adc8', sc.label .. ' | ')
            end
        end
        if shown == 0 then
            add(colors.subtle, 'no shortcut uses this combination (raw: ' .. tostring(raw) .. ') ')
        end
    end
    if block then
        for _, item in ipairs(block) do
            table.insert(items, item)
        end
    end
    window:set_right_status(wezterm.format(items))
end)

----------------------------------------------------------------------------------------------------
-- Ctrl+Click on a file path (src/Program.cs:42, C:\x\y.cs:10, file:// links) opens it in VS Code at that line.
----------------------------------------------------------------------------------------------------
local vscode_cmd = home .. '/AppData/Local/Programs/Microsoft VS Code/bin/code.cmd'

config.hyperlink_rules = wezterm.default_hyperlink_rules() -- keep normal http(s) links
table.insert(config.hyperlink_rules, {
    -- path with a known extension, optional :line[:col]; the drive-letter form (C:\...) is matched too
    regex = [[\b(?:[A-Za-z]:[\\/])?[\w.\-\\/]+\.(?:cs|csproj|sln|cshtml|razor|ts|tsx|js|jsx|json|md|ps1|lua|yml|yaml|sql|py|xml|config|toml)(?::\d+){0,2}\b]],
    format = 'vscodeopen:$0',
})

wezterm.on('open-uri', function(window, pane, uri)
    local target
    if uri:find('^vscodeopen:') then
        target = uri:sub(#'vscodeopen:' + 1)
    elseif uri:find('^file://') then
        target = uri:sub(#'file://' + 1):gsub('^[^/]*', '') -- drop the host part
        target = target:gsub('%%(%x%x)', function(h)
            return string.char(tonumber(h, 16))
        end)
        target = target:gsub('^/(%a:)', '%1') -- /C:/x -> C:/x
        local line = target:match('#L?(%d+)$')
        target = target:gsub('#L?%d+$', '')
        if line then
            target = target .. ':' .. line
        end
    else
        return -- every other link keeps the default behaviour
    end

    target = target:gsub('\\', '/')
    local is_absolute = target:find('^%a:/') or target:find('^/')
    if not is_absolute then
        local cwd = pane:get_current_working_dir()
        local dir = cwd and (cwd.file_path or tostring(cwd)) or nil
        if dir then
            dir = dir:gsub('^/(%a:)', '%1'):gsub('\\', '/')
            target = dir:gsub('/$', '') .. '/' .. target
        end
    end

    wezterm.background_child_process({'cmd.exe', '/c', vscode_cmd, '--goto', target})
    return false -- handled; skip the default opener
end)

return config
