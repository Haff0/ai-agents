# Claude mods

Mods that change how the Claude app looks. They are personal and optional: nothing loads them until you install one on a machine.

| Mod | What it does |
| --- | --- |
| `navy-theme` | Dark navy colors with an animated night beach backdrop: surf, bathers and a small beer party. |
| `navy-theme-still` | The same look with a backdrop that does not move. |

## Install on a machine

Needs PowerShell 7.3 or later and the Claude desktop app. From the workspace root:

```powershell
pwsh -NoProfile -File ai/claude-mods/Install-ClaudeMod.ps1
```

That installs `navy-theme`. For the still version:

```powershell
pwsh -NoProfile -File ai/claude-mods/Install-ClaudeMod.ps1 -Name navy-theme-still
```

Then quit the Claude app completely and open it again. Installing one mod replaces the other. The mod loads from this folder, so a `git pull` brings updates. Run the script again if you move the workspace.

## Remove

```powershell
pwsh -NoProfile -File ai/claude-mods/Install-ClaudeMod.ps1 -Uninstall
```

Add `-Name navy-theme-still` to remove the still version.

## Notes

- The look draws in the desktop and mobile apps only, not in a terminal or an editor.
- Both mods force dark mode.
- Each backdrop is one SVG built in the mod's `hooks/scene.ts`. It must stay under 131,072 characters. A change to the drawing must be made in both mods.
- `make-colors.js` and `make-colors.d.ts` are copied unchanged from the Claude `plugin-authoring` skill.
