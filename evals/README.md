# Agent and prompt evaluations (plan 014)

The harness routes tasks through `IModelRouter`, executes `IAiCliRunner`, validates the production
output contract in live mode, and grades candidates independently in disposable Git repositories.
It supports offline controls, budgeted provider comparisons, independent AI judging, and CI evidence
checks. **Fixture/control scores are not model quality or pricing evidence.**

## Suites and grading

- `evals/cases`: 20 tiny infrastructure smoke fixtures.
- `evals/golden`: 21 behavioral code tasks, 8 C#/.NET 8 and 13 Python, with authored T1–T4 labels.
- A case is JSON-compatible YAML 1.2 (`schemaVersion:1`), with `repo/`, external `reference/`,
  trusted `check.sh`, `filesScope`, and `expectedFiles`. `expectationMode:behavior` uses external
  `expect.sh`; exact mode retains byte comparisons. Checks have bounded 1–300 second timeouts.
- Four independent grades contribute 25 points each: build/syntax checks, file scope, patch
  application against the original commit, and expected behavior/content. No-change answers score 0;
  out-of-scope or symlink candidates fail. Equivalent behavioral solutions can pass.
- The test-writing task must pass correct code and catch three faulty implementations.

Reference answers stay outside the initial workspace. Graders execute trusted scripts directly,
not through a sandbox; run only trusted suites and do not expose provider credentials to untrusted
cases. Provider CLI sandbox options are configured separately. Reports never retain prompts,
patches, credential values or arbitrary CLI output.

## Offline controls (no AI credentials)

```bash
dotnet run --project tests/Hrm.Evals -c Release -- --fake \
  --cases evals/golden --output artifacts/eval-golden --baseline evals/baseline-golden.json

dotnet run --no-build --project tests/Hrm.Evals -c Release -- --fake-compare \
  --cases evals/golden --output artifacts/eval-controls --repeat 1
```

The comparison gate requires every reference to pass with 100 points and every empty control to
fail with 0. JSON, Markdown and a quality-versus-cost SVG preserve unknown cost as `n/a`.
Ordinary tests and the CI smoke job use only these controls/process doubles; they never call paid AI.

## Imported benchmark cases (plan 046)

Cases from an external benchmark are a separate group, never part of `evals/golden` or
`evals/baseline-golden.json`. The importer is offline and currently reads HumanEval-style JSONL
(`task_id`, `prompt`, `canonical_solution`, `test`, `entry_point`):

```bash
dotnet run --project tests/Hrm.Evals -c Release -- --import-eval \
  --source humaneval --input <local-file.jsonl> --output evals/imported [--max-cases 20] [--controls run|skip]
```

- Output goes to `evals/imported/<source>/<id>/` (git-ignored: only the importer script is committed
  until the dataset license is confirmed from its original page) with `import-report.json/.md`.
- `--controls run` (default) proves each case before it is kept, with no AI: the reference must grade
  100, an unchanged workspace must grade 0, and `expect.sh` must fail on the unsolved `repo/`. Failed
  cases are deleted and listed with reasons. `--controls skip` only converts; those cases carry no
  evidence they are usable.
- Controls run the case scripts through `bash` and `python3` **without a sandbox**: import only files
  you trust and keep credentials out of the environment. On Windows the default `bash` can be the WSL
  launcher, which makes every control fail (fail-closed); use Git Bash or Linux/CI.
- `expectedTier` is a size-based assumption (≤5 solution lines T1, ≤12 T2, else T3), not a label.
- Case ids start with `imported-`. `EvalReports` writes such results to `eval-results-imported.json`
  and a separate `report.md` section; `eval-results.json` and the first table stay as they are, and
  `MeetsBaseline` ignores them. Do not pass `--baseline evals/baseline-golden.json` to a run over
  `evals/imported/*`: it holds no imported entries and that verdict would be FAIL.

Running a real model on these cases is **live acceptance, not part of plan 046** (plans 014/043):

```bash
dotnet run --project tests/Hrm.Evals -c Release -- --live \
  --config <private-config.json> --cases evals/imported/<source> --output artifacts/eval-imported
```

Use a config without `Baseline`, set `MaxUsd` and `MaxCalls` (shared by implementer, triage and judge
calls, as above), keep `Repetitions` small, and keep the 20-case import limit for the first run.
Do not submit such a run as the quality evidence in `evals/evidence/current.json`, which is defined
over the golden matrix. Results are model quality on public problems, not on this repository's work.

## Provider experiments

Start with `evals/live.example.json`, replace placeholder model IDs with supported IDs, configure
verified `Pricing.Models` or `Pricing.Billing` subscription mode, and bind credentials through
provider `EnvWhitelist` or an existing CLI login. Placeholder models are rejected before paid calls.

```bash
dotnet run --project tests/Hrm.Evals -c Release -- --live \
  --config <private-or-committed-config.json> --cases evals/golden --output artifacts/eval-live
```

`CaseIds` selects a subset; `Repetitions` is 1–5; implementer evaluations cannot exceed 200.
`PromptFiles`/`PromptFile` load actual versioned instructions; examples include `director/roles.md`
(`PromptVersion: roles-v1`) and the implementer skill. `PromptPrefix` supports additional controls.
Model responses need valid completed `.ai-run/*` artifacts; exit 0 alone cannot pass.

By default the production router uses offline fallback. A variant's optional `TriageTier` is an
explicit control, not measured AI triage. Add a top-level `Triage` object, e.g.
`{"Cli":"claude","Model":"<supported-cheap-model>","TimeoutSeconds":5}`, to exercise production
`CliTriageModel` + `LlmComplexityTriage`. Its provider must be configured in AiCli. Live triage and
controlled tiers are mutually exclusive. Triage calls share the experiment budget and their
usage/cost/latency are recorded separately and included in comparison totals when known.

`MaxUsd` admission limit and `MaxCalls` run limit are shared by implementer, triage and judge calls.
Reservations use the plan-007 pricing calculator. Known actual cost settles reservations; unknown
or interrupted calls retain the reservation and stop further calls. Subscription calls count against
MaxCalls while token-based USD remains unknown. **Reservations cannot guarantee a provider invoice
cap:** one call can exceed its estimate; record that overrun and stop. Configure provider-side caps
when a strict billing limit is required.

Comparison artifacts contain raw safe samples, median/min/max score, pass rate, time and total
usage/USD; missing values stay unknown. Manifests fingerprint source files, cases and loaded prompts.
Incremental `history/<experiment-id>/experiment.json` survives later budget stops. For database
history set `StoreDatabase:true`, apply `AddEvaluationExperiments` with normal EF migrations and bind
`ConnectionStrings__Default` (and optional `HRM_EVAL_TENANT_ID`, default tenant otherwise).
`EvaluationExperiments` has tenant filters/write guards and RLS; DB readiness is checked before AI.

## Independent judge and calibration

Add the `Judge` object from `evals/judge.example.json` to your experiment. The OpenAI-compatible HTTPS
chat/completions transport uses the named API-key variable, temperature 0 and bounded max_tokens.
The judge must use a different model from the candidate. `code-review-v1` weights correctness 60%,
clarity 20%, maintainability 20%, each 0–4. Task/patch are marked untrusted data. Only scores are
retained; odd 1/3/5 repetitions report median/min/max. Malformed responses fail closed.

Judge calls consume the same budget. Configure verified prices for the judge model. `CostUsd` in
an individual EvalResult is implementer cost; `TotalCostUsd` includes all known stages.
`router-labels.*` shows correct/below/above authored tier labels. `recommendations.md` proposes the
lowest observed cost among configurations with ≥3 passing repetitions and known total costs in
completed provider experiments. It never automatically changes runtime router rules.

Humans fill `evals/calibration.example.json` with entries such as
`{"CaseId":"pagination","Variant":"candidate","Accept":true}`. Use authentic labels:

```bash
dotnet run --project tests/Hrm.Evals -c Release -- --calibrate \
  --experiment artifacts/eval-live/history/<id>/experiment.json \
  --labels <human-labels.json> --output artifacts/eval-calibration
```

Default gate: ≥10 distinct labeled case/configurations, all with valid judge comparisons, and ≥80%
agreement. Missing/invalid evidence fails; fixture experiments are rejected.

## CI and evidence gate

`ci.yml` runs both suites, negative controls, unit/integration tests and evidence-verifier tests.
Role/skill/router/pricing/adapter changes additionally require a completed provider experiment at
`evals/evidence/current.json`. Copy the metrics-only experiment JSON from a live run on the current
sources. The gate checks current source/case fingerprints, actual role/implementer prompt sources,
complete case/config/repetition matrix, production contract, budget and quality policy. At least
2 configurations × 2 repetitions × all 21 golden tasks are required by the initial policy.

Policy is read from the **base revision**, preventing a change from lowering its own threshold.
If `evals/evidence/baseline.json` exists on the base revision, regressions are also compared against
that protected provider report. Until an authentic provider baseline exists, the reference-grade
minimum policy applies; this is not a claim that models have achieved that baseline. Reports are
declarations produced by the trusted harness, not cryptographic proof of provider provenance.

`eval-live.yml` runs provider comparisons manually or weekly when repository variable
`HRM_LIVE_EVAL_ENABLED=true`. Set `HRM_EVAL_CONFIG` to a committed configuration with valid models and
bind provider secrets in GitHub. Only selected claude/codex/gemini CLIs are installed using Worker
Dockerfile version pins. Scheduled runs are disabled until explicitly configured; offline CI
needs no provider secrets. Artifacts are retained 90 days. The job doesn't publish reports or PRs.

## Verification remaining

Local process/HTTP doubles verify the production pipeline, strict graders, usage, limits, median,
calibration and CI failures; PostgreSQL tests verify migration, history, tenant isolation and RLS.
On 2026-10-14 authenticated Codex (including `--ephemeral`) failed before model work with
`failed to initialize in-process app-server client: Read-only file system` in this cloud runtime.
Successful ≥2-model comparisons, live judge-human calibration, evidence-based registry changes,
and running the configured provider workflow on GitHub remain live acceptance checks.
