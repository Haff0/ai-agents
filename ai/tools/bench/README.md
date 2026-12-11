# Harness benchmark

Measures whether a change to the harness (rules, skills, hooks, settings) makes Claude better or worse on real past tasks, instead of guessing. Each case is a finished task with a known good commit. Each variant is a snapshot of the harness. Every case runs once per variant with `claude -p` under hard caps, and the result is compared with the real commit.

Running a benchmark calls another Claude process and costs money: run it only when the user asks for it.

## Files

| File | Purpose |
|---|---|
| `Save-HarnessSnapshot.ps1 -Name <variant> [-FromDir <folder>]` | Copies the harness (`CLAUDE.md`, `AGENTS.md`, `.claude`, `ai`, `ai-project`, `documentation/lessons`, other AI config folders) to `%LOCALAPPDATA%/AiKit/bench/harness/<variant>` |
| `Invoke-HarnessBench.ps1 -Cases <glob> -Variants a,b` | Runs every case x variant; `-SetupOnly` stops before calling Claude |
| `Compare-BenchRuns.ps1 [-Run <id>]` | One row per run, then averages per variant |
| `ai-project/bench/cases/*.json` | The cases (project-specific); template: `_template.json.example` |

## Steps

1. Pick about 5 finished tasks: 2 small, 2 medium, 1 with migration or backport. For each, write a case file: `base` = parent of the fix, `reference` = the fix, `prompt` = the ticket text as given (no hints from the fix), and optional `mustContain` regexes for added lines a correct fix needs.
2. Save the variants: `-Name current` from the workspace; an older harness from a folder exported from the root repo history (`git archive <ref>`, a root repo Git action that needs the user's request with the word `ai`).
3. Check the setup for free: `Invoke-HarnessBench.ps1 ... -SetupOnly -Keep`, look at the run folder and `prompt.md`, then remove `worktree/bench/<run>`.
4. Run for real, then `Compare-BenchRuns.ps1`. Read `candidate.diff` next to `reference.diff` for each case before calling a variant better: recall, precision and `mustContain` are proxies.
5. Re-run after each model change or harness trim. Run each case at least twice per variant when differences are small: single runs are noisy.

## How a run is isolated

- Folder `worktree/bench/<run>/<case>-<variant>`: a copy of the snapshot with its own empty Git repo (so scripts that commit or push docs cannot reach the root repo), a junction `src` to the workspace `src`, and a detached worktree of the case repo at `base` (created through the Git gateway).
- Caps: `CLAUDE_CODE_MAX_TURNS` (`-MaxTurns`, default 60), `--max-budget-usd` (`-MaxBudgetUsd`, default 3; client estimate, can overshoot a little), wall clock `-TimeoutSec` (default 1800, kills the process tree). `AI_CALL_DEPTH=1` stops the agent from calling other AIs.
- Permission mode `acceptEdits` by default: file edits run, shell commands outside the allow list are denied. The workspace hooks in the snapshot still apply.
- The prompt tells the agent not to build, test, commit, push or touch Jira, the same for every variant. So the benchmark measures research, decision and code quality, not the fast-build path.

## Outputs

`%LOCALAPPDATA%/AiKit/bench/results/<run>/<case>-<variant>/`: `prompt.md`, `claude.json` (raw `claude -p` result), `candidate.diff`, `reference.diff`, `result.json` (turns, minutes, cost, new tokens = input + cache write + output, file recall/precision, `mustContain` hits). Worktree and run folder are removed after each run unless `-Keep`.

## Limits

- Not run end to end yet: `src/` had no repos on the machine where it was written.
- Quality is a proxy; a different but correct fix scores low recall. Judge `candidate.diff` yourself or with a reviewer agent.
- The case repo must be checked out under `src/<repo>` with the `base` and `reference` commits fetched.
