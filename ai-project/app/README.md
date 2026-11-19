# Files of the AI-Tool-Management app

These files belong to the .NET app (solution `AI-Tool-Management.sln`, projects `Hrm.*`), not to the shared kit in `ai/`. The app code is not in this repository (`src/` only holds the other projects), so the files are parked here instead of at the repo root, where CI would run against a solution that does not exist.

| File | Purpose |
|---|---|
| `.github/workflows/ci.yml`, `release.yml`, `sandbox.yml`, `aitask-cli.yml`, `eval-live.yml` | CI, release, sandbox image, `aitask` CLI packaging and the budgeted provider eval. |
| `docker-compose.yml`, `.dockerignore` | Local stack for the API, worker and their services. |
| `CHANGELOG.md` | Release notes and release rules of the app. |
| `.editorconfig` | Section for the EF migrations folder; append it to the app repo's `.editorconfig`. |

To use them, copy them to the root of the app repo with the same relative paths. The generic root files that stay in this repo are `.editorconfig`, `.csharpierrc.yaml` and `.csharpierignore` (used by the `dotnet` pack of the kit).
