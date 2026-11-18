# Deploy log 2026-11-08 (tag v0.1.0-rc1)

Status: **NOT DEPLOYED.** Release blocked at the evidence gate; no image published, no VM touched.

## Commands actually run
| # | Command | Result |
|---|---------|--------|
| 1 | `gh release list --repo Haff0/AI-Tool-Management --limit 5` | empty: no releases |
| 2 | `gh run list --branch main --limit 5` | main commit 87006aa: `aitask CLI` success, `Sandbox` failure |
| 3 | `git tag --list 'v*'`, `ls evals/evidence` | no tags; `evals/evidence` missing |
| 4 | `git fetch origin`; compared HEAD and origin/main | both 87006aa |
| 5 | `git tag -a v0.1.0-rc1 -m 'Release v0.1.0-rc1' 87006aa` | tag created |
| 6 | `git push origin v0.1.0-rc1` | pushed; started Release run 42456049503 |
| 7 | `gh run view 42456049503` and `--log-failed` | `validate` failed; `images` and `publish` skipped |
| 8 | `gh secret list`, `gh variable list` | both empty: no provider keys, no eval config |

## Why it failed
`scripts/ci/eval-quality-gate.py` in job `validate`:
`Eval quality evidence: FAIL ... evals/evidence/current.json not found`.
The release gate requires live-eval evidence committed as `evals/evidence/current.json`.

## NOT done
- No images built, scanned or pushed to GHCR; no `release.json`; no GitHub Release.
- `deploy.sh check` and `deploy.sh deploy` were never run. No VM, environment (staging/production) or access was provided, and the script must run on a Linux VM with Docker.
- Live eval (`eval-live.yml`) was not run: the repo has no ANTHROPIC/OPENAI/GEMINI secrets, so it would fail. Evidence was not fabricated.
- The Sandbox workflow failure on 87006aa was not diagnosed (root cause unknown).
- Gates were not bypassed.

## State left behind
- Remote tag `v0.1.0-rc1` exists on 87006aa and must not be reused. The next release is `v0.1.0-rc2`.

## To unblock
1. Add provider secrets (and optionally `HRM_EVAL_CONFIG`) in GitHub repo settings; run workflow "Provider eval" via workflow_dispatch.
2. Download artifact `provider-eval-evidence`; commit its experiment.json as `evals/evidence/current.json`; wait for green CI on main.
3. Review `deploy/release-policy.json` (`rollbackCompatibleFrom` is empty); update CHANGELOG.
4. Tag `v0.1.0-rc2` and push.
5. On the Linux VM: `gh release download v0.1.0-rc2 --pattern release.json ...`, then `bash deploy/deploy.sh check ...`, then `bash deploy/deploy.sh deploy ...` (see documentation/operations/release-deployment.md).

## Addendum: direct install on this Windows machine (IIS), not the Docker Compose release flow
This machine is the real target. The release flow (`deployment.py`) was NOT used: no release images exist and it rejects Windows.
Gates (evidence, release.json, backup/rollback automation of deployment.py) are bypassed by the user's decision ("bỏ qua"); version label is `0.1.0-local`.

### Done (commands run in this session, non-admin)
- Verified IIS (W3SVC running) and ASP.NET Core Module present (user installed IIS features + Hosting Bundle in an elevated shell).
- `dotnet publish src/Hrm.Api -c Release -p:Version=0.1.0-local -o C:\Users\phung\hrm-deploy\api`
- `dotnet publish src/Hrm.Worker ... -o C:\Users\phung\hrm-deploy\worker`
- `docker compose up -d --wait` in `hrm-deploy\infra` (project hrm-iis): postgres:16, redis:7, rabbitmq:3.13, bound to 127.0.0.1, random passwords in `infra\.env`.
- `dotnet tool install dotnet-ef --tool-path hrm-deploy\tools`; `dotnet-ef migrations script --idempotent` (2700 lines, 0 DROP); applied via `docker exec psql`: 33 rows in `__EFMigrationsHistory`.
- Generated 4 API keys (raw in `secrets.txt`, SHA-256 in appsettings), notification key, API/Worker `appsettings.Production.json`; Worker planner = Cli/claude/claude-sonnet-5-5 from `.env.local`, token copied to `worker.env`.
- Test run of API via `dotnet Hrm.Api.dll` on port 18090: `/api/version` OK, postgres/redis/rabbitmq Healthy, Worker/Laya/AI Degraded (not running yet).
- Tested backup commands (`pg_dump -Fc` + `pg_restore --list` inside container): OK.

### NOT done (needs elevated shell)
- `hrm-deploy\install.ps1` has NOT been run: no `C:\hrm` layout/ACL, no IIS site/app pool, no Worker scheduled task, no backup task.
- Worker never started; sandbox end-to-end never exercised; no off-host backup; TLS not configured (local-only 127.0.0.1:8080).
- Docker Desktop auto-start at sign-in not verified.
