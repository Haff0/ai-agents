-- Blank WezTerm: the shared look, stock keys, one PowerShell tab, no workspaces, panes or header.
-- Opened from the startup question in ~/.wezterm.lua (it runs as its own wezterm-gui process).
local wezterm = require 'wezterm'
local config = wezterm.config_builder()

require('design').apply(config) -- ~/.wezterm/design.lua
config.default_prog = {'pwsh.exe', '-NoLogo'}
config.default_cwd = wezterm.home_dir

return config
