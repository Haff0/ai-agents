# Claude mods

Mods that change how the Claude app looks. They are personal and optional: nothing loads them until you install one on a machine.

| Mod | What it does |
| --- | --- |
| `navy-theme` | Dark navy colors with an animated night beach backdrop: surf, bathers and a small beer party. |

## Install on a machine

Needs PowerShell 7.3 or later and the Claude desktop app. From the workspace root:

```powershell
pwsh -NoProfile -File ai/claude-mods/Install-ClaudeMod.ps1
```

Then quit the Claude app completely and open it again. The mod loads from this folder, so a `git pull` brings updates. Run the script again if you move the workspace.

## Remove

```powershell
pwsh -NoProfile -File ai/claude-mods/Install-ClaudeMod.ps1 -Uninstall
```

## Notes

- The look draws in the desktop and mobile apps only, not in a terminal or an editor.
- `navy-theme` forces dark mode.
- The backdrop is one SVG built in `navy-theme/hooks/scene.ts`. It must stay under 131,072 characters.
- `make-colors.js` and `make-colors.d.ts` are copied unchanged from the Claude `plugin-authoring` skill.
