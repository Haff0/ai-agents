# Company WezTerm setup

Copy of the WezTerm setup in daily use on the work machine: a startup question (full workspaces or a blank window), a shared look, and four workspaces (HOME, REVIEW, MANAGE, Monitor). It is separate from the setup in the parent folder, and `../Install-WezTermSetup.ps1` does not install it.

## Files

| File here | Live location | Purpose |
|---|---|---|
| `wezterm.lua` | `~\.wezterm.lua` | Startup question, keys, workspaces, header |
| `wezterm-blank.lua` | `~\.wezterm-blank.lua` | Blank window: shared look, one PowerShell tab |
| `design.lua` | `~\.wezterm\design.lua` | Theme, font, colours, window and tab style |
| `panes/*.ps1` | `~\.wezterm-panes\` | Self-refreshing panes: repos, pull requests, Jira, review queue |
| `panes/jira-team.example.txt` | `~\.wezterm-panes\jira-team.txt` | Template; the real team list is not committed |
| `wezterm-monitor.ps1` | `~\.wezterm-monitor.ps1` | Monitor panes: system, AI usage limits, processes |
| `wezterm-clock.ps1` | `~\.wezterm-clock.ps1` | Monitor clock pane |

The screensaver (`~\.wezterm-saver\`) is not included.

## Requirements

- Windows, PowerShell 7, WezTerm 20240203 or later, `git`.
- Repositories under `~\source\repos\Claude` (`company_root` in `wezterm.lua`).
- User environment variables for the Jira pane: `JIRA_BASE_URL`, `JIRA_EMAIL`, `JIRA_API_TOKEN`.
- User environment variables for the pull request pane: `BB_EMAIL` and `BB_TOKEN`, or `BITBUCKET_ACCESS_TOKEN`.

## Restore

Run from the workspace root. These commands overwrite the live files.

```powershell
$src = 'ai/tools/wezterm/personal/company'
New-Item -ItemType Directory -Force $HOME\.wezterm, $HOME\.wezterm-panes\state | Out-Null
Copy-Item $src/wezterm.lua $HOME\.wezterm.lua
Copy-Item $src/wezterm-blank.lua $HOME\.wezterm-blank.lua
Copy-Item $src/design.lua $HOME\.wezterm\design.lua
Copy-Item $src/wezterm-monitor.ps1 $HOME\.wezterm-monitor.ps1
Copy-Item $src/wezterm-clock.ps1 $HOME\.wezterm-clock.ps1
Copy-Item $src/panes/*.ps1 $HOME\.wezterm-panes
if (-not (Test-Path $HOME\.wezterm-panes\jira-team.txt)) { Copy-Item $src/panes/jira-team.example.txt $HOME\.wezterm-panes\jira-team.txt }
```

## Save changes back

```powershell
$src = 'ai/tools/wezterm/personal/company'
Copy-Item $HOME\.wezterm.lua $src/wezterm.lua
Copy-Item $HOME\.wezterm-blank.lua $src/wezterm-blank.lua
Copy-Item $HOME\.wezterm\design.lua $src/design.lua
Copy-Item $HOME\.wezterm-monitor.ps1 $src/wezterm-monitor.ps1
Copy-Item $HOME\.wezterm-clock.ps1 $src/wezterm-clock.ps1
Copy-Item $HOME\.wezterm-panes\*.ps1 $src/panes
```

Review the diff before committing: `panes/jira-mine.ps1` here uses made-up names in its header comment, and `jira-team.txt` must stay out of the repository.
