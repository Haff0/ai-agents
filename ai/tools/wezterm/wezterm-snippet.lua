-- Plan 047: paste into ~/.wezterm.lua (personal config, not committed). Nothing here replaces existing blocks.
-- Not run by the repo; UNVERIFIED until pasted into a real WezTerm config.

-- 1) Path to this repo's session script (forward slashes). Set the AI_KIT_REPO environment variable to the
--    workspace root; the fallback below is a placeholder you must edit if the variable is not set.
local ai_repo = os.getenv('AI_KIT_REPO') or (wezterm.home_dir .. '/source/repos/<workspace-folder>')
local ai_shell_script = ai_repo:gsub('\\', '/') .. '/ai/tools/wezterm/session.ps1'

-- 2) Find or create the fixed AI-SHELL pane. wezterm cli needs the GUI to be up, so wait a few seconds first.
local function ensure_ai_shell()
    wezterm.background_child_process {'pwsh.exe', '-NoLogo', '-NoProfile', '-Command',
                                      'Start-Sleep -Seconds 4; & "' .. ai_shell_script .. '"'}
end

-- 3) Call it at the end of the existing 'gui-startup' handler:
--        ensure_ai_shell()
--    and optionally bind a key (add to config.keys):
--        {key = 'a', mods = 'ALT', action = wezterm.action_callback(function() ensure_ai_shell() end)}

-- 4) To route Claude's PowerShell commands through AI-SHELL (plan 047 Phase 3), the claude pane must start with
--    AI_SHELL_ROUTE=1. In create_ai_tab, change the CLAUDE label's command from 'claude' to:
--        "$env:AI_SHELL_ROUTE='1'; claude"
--    Without that variable the hook only logs and warns; it never blocks or reroutes.
