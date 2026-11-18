## COR-20261023-001
- Status: recorded; occurrence: 1.
- Scope: workspace Git inspection.
- User correction: libs/ConnectAI is an independent Git repository with its own .git.
- Agent error: concluded that ConnectAI had no uncommitted changes after inspecting the parent AI-Tool repository instead of confirming the target Git root.
- Impact: the previous explanation omitted the nested repository changes; no files were changed during that inspection.
- Corrective action: verified libs/ConnectAI with git rev-parse --show-toplevel and git status --short, then handled the authorized commit in that repository.

## COR-20261028-001
- Status: recorded; occurrence: 1; severity: low.
- Scope: AI-Tool plan customer overview skill and template.
- User correction: customer overviews do not ensure applicable requirements of `ai/skills/docs-author/references/AI_DOCUMENTATION_PLAYBOOK.md`; the template must support that playbook.
- Agent error: the initial overview skill/template prescribed a short seven-question format without making the docs-author survey, preservation inventory, labelled callouts and playbook review mandatory. The plan 048 sample omitted those presentation safeguards.
- Impact: the generated overview could omit local context or leave readiness/operational limits without the required signalling and logged review. This finding concerns documentation; no runtime behavior is established.
- Corrective action: require docs-author and its playbook when generating/updating overviews, add a template-specific review mapping, revise the template and plan 048 sample, and record document-inspection evidence and remaining limits. Preserve existing user edits and unrelated files.

## COR-20261028-002
- ID note: recorded as COR-20261028-001 in commit 550b1f3; renumbered at merge because another session had created a different COR-20261028-001 (customer overview skill/template) the same day. Content below is unchanged.
- Status: recorded; occurrence: 1.
- Scope: workspace, ngôn ngữ trả lời cho người dùng (mọi task).
- User correction: phải trả lời bằng tiếng Việt; chỉ giữ tiếng Anh cho từ khoá và thuật ngữ chuyên ngành.
- Agent error: báo cáo cuối lượt làm việc plan 046 viết phần lớn bằng tiếng Anh dù người dùng làm việc bằng tiếng Việt và tài liệu/log của workspace bằng tiếng Việt.
- Impact: người dùng phải yêu cầu viết lại; không có file code nào bị ảnh hưởng.
- Corrective action: từ nay mọi phản hồi trong chat viết bằng tiếng Việt; chỉ giữ tiếng Anh cho tên file, code, lệnh, từ khoá (như `result:`, `needs input:`) và thuật ngữ kỹ thuật (worktree, importer, control, timeout...).

## COR-20261029-001
- Status: recorded; occurrence: 1; severity: low.
- Scope: AI-Tool plan documentation checkout (writing plans 061, 062 and 063).
- User correction: after the agent created the plans in worktrees, the user asked whether that was intended and then instructed: merge them into main and write plans directly on main from now on.
- Agent error: created plans 061 to 063 (plan, overview, task log, index rows) in separate worktrees and branches although `ai/rules/worktree.md` grants a standing exception to write plan documentation directly on `main`, and the main checkout was on `main`. The agent followed the earlier sessions' pattern and the background-session instruction to isolate edits, and did not tell the user that the isolation instruction conflicted with the standing exception, so the user could not decide which one applied.
- Impact: three unmerged branches and worktrees; the three index files (`plans/README.md`, `plans/overviews/README.md`, `plan-tasks/README.md`) conflicted on merge; the worktree directory for plan 062 kept a stale name because it could not be moved while in use. Documentation only; no code changed.
- Corrective action: merged the three branches into local `main` (merge `16123b3`, not pushed) and removed their worktrees and branches. The main checkout held another session's uncommitted edits, so the merge was built in a temporary worktree, `main` was advanced, and the three index files were three-way merged into the existing working copies; their uncommitted hunks were preserved. For later plans: check `git status` first, preserve unrelated uncommitted edits, stage only the task's files or hunks, and raise any conflict between a harness isolation guard and this standing exception instead of choosing silently. The harness guard is real: an Edit on the main checkout was rejected in this session ("call EnterWorktree first"); writing directly on `main` needs the user to set `"worktree": {"bgIsolation": "none"}` in `.claude/settings.json`.

## COR-20261104-001
- Status: recorded; occurrence: 1; severity: low.
- Scope: AI-Tool task checkouts (implementing plan 065).
- User correction: asked why the worktree was created in `.claude/worktrees` instead of the root `worktree` folder, and had it moved to `worktree/wt-AI-Tool/plan-065-haff-clear-messages`.
- Agent error: called `EnterWorktree` by name to satisfy the background-session isolation guard and accepted its default location `.claude/worktrees/<name>`, although `ai/rules/worktree.md` and `AGENTS.md` define `worktree\wt-<Repo>\<slug>`. The `AGENTS.md` clause "or, when a tool creates them for this repo, under `.claude\worktrees\`" allowed this, and neither the rules nor the `plan-task`/`task-workflow` skills said how to satisfy the guard with the right path.
- Impact: the checkout sat where `.claude/routines/cleanup-worktree-weekday` does not scan and where `.gitignore` does not hide it; it had to be moved with `git worktree move` after leaving the worktree session.
- Corrective action: moved the worktree; removed the `.claude\worktrees` allowance from `AGENTS.md`, added the create-first-then-`EnterWorktree`-with-`path` procedure to `ai/rules/worktree.md`, and ignored `/.claude/worktrees/` in `.gitignore`.
