-- The look of WezTerm, in one place. Every config that should look the same does:
--     local design = require 'design'   -- found in ~/.wezterm/
--     design.apply(config)
-- Used by ~/.wezterm.lua (full workspaces) and ~/.wezterm-blank.lua (blank window). Behaviour (keys, workspaces,
-- header, startup question) stays in those files. The screensaver keeps its own look (~/.wezterm-saver/saver.lua).
local wezterm = require 'wezterm'
local M = {}

-- Pick the look by changing `theme` (one of the names below). bg = terminal background, bar = tab bar / strip background,
-- surface = inactive tab, hover = hovered "+" button, subtle = dim text, split = pane divider.
local themes = {
    midnight = {bg = '#181a2f', bar = '#11121f', surface = '#2a2d4a', hover = '#3a3e63', subtle = '#8b90b8', split = '#89b4fa', opacity = 0.95},
    teal = {bg = '#0f2a2e', bar = '#0a1d20', surface = '#1f4046', hover = '#2c5860', subtle = '#7fa8ad', split = '#94e2d5', opacity = 0.88},
    plum = {bg = '#241a33', bar = '#1a1226', surface = '#3b2d52', hover = '#4d3b6b', subtle = '#a393c2', split = '#cba6f7', opacity = 0.88},
    mocha = {bg = '#1e1e2e', bar = '#181825', surface = '#313244', hover = '#45475a', subtle = '#6c7086', split = '#cba6f7', opacity = 0.95},
}
local theme = themes.midnight

-- Colours of the tab bar, also used by the header of the full config.
local colors = {
    base = theme.bar, -- bar background, and the dark text on a colored tab
    surface = theme.surface, -- inactive tab / strip item
    text = '#cdd6f4',
    subtle = theme.subtle,
    red = '#f38ba8',
    neutral = '#a6adc8', -- soft grey-blue: active tab / strip item of a workspace that has no colour of its own (WS 5..9)
}
M.colors = colors

-- Accent of each named workspace: its item on the workspace strip and its active tab.
local workspace_color = {
    HOME = '#f5c2e7', -- pink
    REVIEW = '#cba6f7', -- mauve
    MANAGE = '#89b4fa', -- blue
    Monitor = '#a6e3a1', -- green
}
M.workspace_colors = workspace_color

-- Flat tabs: " <number> <title> ". The active tab takes the color of its workspace; a dot marks a background tab
-- where something new was printed (not in Monitor, whose panes redraw all the time).
local function format_tab_title(tab, tabs, panes, cfg, hover, max_width)
    local title = tab.tab_title ~= '' and tab.tab_title or tab.active_pane.title
    local ok, mux_window = pcall(wezterm.mux.get_window, tab.window_id)
    local ws = ok and mux_window and mux_window:get_workspace() or nil
    local bg, fg = colors.surface, colors.subtle
    if tab.is_active then
        bg, fg = workspace_color[ws] or colors.neutral, colors.base
    elseif hover then
        fg = colors.text
    end
    local unseen = false
    if not tab.is_active and ws ~= 'Monitor' then
        for _, p in ipairs(panes) do
            local role = p.user_vars and p.user_vars.role
            if p.has_unseen_output and role ~= 'watch' and role ~= 'view' then
                unseen = true
            end
        end
    end
    return {
        {Background = {Color = bg}},
        {Foreground = {Color = fg}},
        {Text = ' ' .. (tab.tab_index + 1) .. ' ' .. wezterm.truncate_right(title, math.max(1, max_width - 7)) .. (unseen and ' ●' or '') .. ' '},
    }
end

function M.apply(config)
    -- Reload open windows when this file changes.
    wezterm.add_to_config_reload_watch_list(wezterm.home_dir .. '/.wezterm/design.lua')

    config.color_scheme = 'Catppuccin Mocha'
    config.font = wezterm.font 'JetBrains Mono' -- bundled with WezTerm; Nerd symbols come from its built-in fallback
    config.font_size = 11.0
    config.window_background_opacity = theme.opacity -- see-through window; lower = more transparent
    config.window_decorations = 'RESIZE' -- no title bar; the window edge still resizes
    config.initial_cols = 160
    config.initial_rows = 44
    config.window_padding = {left = 8, right = 8, top = 6, bottom = 6}
    config.inactive_pane_hsb = {saturation = 0.8, brightness = 0.55} -- the pane you are in stays bright, the rest dims
    config.colors = {
        background = theme.bg,
        split = theme.split, -- divider between panes
        tab_bar = {
            background = theme.bar,
            new_tab = {bg_color = theme.surface, fg_color = theme.subtle},
            new_tab_hover = {bg_color = theme.hover, fg_color = '#cdd6f4'},
        },
        cursor_bg = '#f5e0dc',
        cursor_border = '#f5e0dc',
    }
    -- Claude Code (dark-ansi theme) paints inline code in ANSI bright blue; make that slot pink, like the Codex look.
    local scheme = wezterm.color.get_builtin_schemes()[config.color_scheme]
    if scheme and scheme.brights then
        local brights = {table.unpack(scheme.brights)}
        brights[5] = '#f38ba8' -- brights = black, red, green, yellow, blue, magenta, cyan, white
        config.colors.brights = brights
    end
    config.default_cursor_style = 'BlinkingBar'
    config.cursor_blink_rate = 600
    config.use_fancy_tab_bar = false
    config.hide_tab_bar_if_only_one_tab = false
    config.tab_bar_at_bottom = false
    config.tab_max_width = 26

    wezterm.on('format-tab-title', format_tab_title)
end

return M
