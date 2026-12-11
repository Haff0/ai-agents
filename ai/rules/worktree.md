# Quy tắc: luôn thực hiện task trong git worktree

> Mọi lệnh `git ...` chạy qua git gateway: `ai/rules/git-gateway.md`.

## Khi nào áp dụng

- Mọi task sửa file (plan trong `documentation/plans/`, Jira task, hoặc việc được yêu cầu trực tiếp) làm trong một git worktree riêng; không sửa code trực tiếp ở checkout chính.
- Không cần worktree khi: task chỉ đọc/nghiên cứu; hoặc chỉ sửa file trong `<docs-dir>/` (mục "Docs của task").

## Vị trí

- `worktree\wt-<Repo>\<slug>` (tính từ thư mục gốc workspace), `<Repo>` thuộc `repos` của `ai/project.json`. `<git-root>` = `<reposDir>\<Repo>` (`reposDir` trong `ai/project.json`, mặc định `src`).
- `<slug>` kebab-case, ví dụ `abc-123-filter-by-date`. Không trộn checkout giữa các repo.
- `worktree/` nằm trong `.gitignore` của workspace; không commit thư mục này.
- Không tạo checkout ở `.claude\worktrees\` (đường dẫn mặc định của `EnterWorktree`; routine `cleanup-worktree-weekday` không quét thư mục đó).

### Khi phiên nền bắt buộc `EnterWorktree`

Phiên nền từ chối sửa file ở checkout chính cho tới khi vào worktree. Không gọi `EnterWorktree` theo tên (nó tạo ở `.claude\worktrees\`). Thứ tự:

1. Tạo checkout đúng chỗ: `git -C <git-root> worktree add <workspace>\worktree\wt-<Repo>\<slug> -b <branch> <base>` (xem "Tạo worktree").
2. Vào bằng `EnterWorktree` với tham số `path` trỏ tới thư mục đó.
3. Kiểm tra `rev-parse --show-toplevel`, `branch --show-current`, `status --short`, `remote -v`.

## Tạo worktree

1. `git -C <git-root> fetch origin`
2. `git -C <git-root> pull --ff-only origin <base>`; base là `devBranch` của đúng repo trong `ai-project/repos.json` (không giả định `origin/dev`; xem `ai-project/workspace.md` và L-005).
3. `git -C <git-root> worktree add <path> -b <branch> <base>`
   - Nhánh plan: `plan/<plan-id>` (`<plan-id>` dạng `NNN-ten-plan`), mặc định của `New-TaskWorktree.ps1 -Plan <plan-id>`.
   - Nhánh Jira task: theo skill `git-conventions` (`<type>/<KEY>-<Short-description>`); task FE bỏ qua skill này.
4. Kiểm tra bắt buộc, không bỏ qua: `git -C <path> rev-parse --show-toplevel`, `branch --show-current`, `status --short`, `remote -v`. Gọn trong một lệnh: `pwsh -NoProfile -File ai/tools/Get-RepoSnapshot.ps1 -Path <path>`. Có `.git` không đủ để chứng minh checkout dùng được.

Repo có `sparseExcludePatterns` trong `ai-project/repos.json` (ví dụ `BoApi/Entities/Migrations/` cũ) được `New-TaskWorktree.ps1` áp sparse-checkout mặc định; truyền `-FullCheckout` nếu task cần thao tác file bị loại trừ.

## Docs của task (luôn trên `main`)

Người dùng đã cho phép thường trực sửa, commit và push mọi file trong `<docs-dir>/` (log, plan, research, evidence, bảng theo dõi) lên `origin/main` của repo gốc, trong cùng task. Không hỏi lại, không tạo worktree cho các file này.

- Sửa trực tiếp ở checkout chính đang ở `main`. Đang ở nhánh khác thì không tự đổi nhánh: báo người dùng.
- Publish bằng `ai/tools/Finish-Task.ps1` (task có log) hoặc `ai/tools/Publish-Docs.ps1 -Paths <file...> -Message <msg>`. Chỉ file của task; không `git add -A`, không `--force`.
- Phạm vi chỉ `<docs-dir>/`. Code, test, script, cấu hình, migration theo các mục khác.
- Docs lỡ nằm trong worktree (ví dụ phiên nền): đưa phần `<docs-dir>/` về `main` rồi publish; không merge nguyên nhánh code.
- Push lỗi: ghi nguyên văn lỗi vào log và báo; không nói là đã push.

## Trong khi làm task

- Mọi sửa file, build, test, format, commit của task nằm trong worktree. Build/test theo `ai/rules/build-test.md`, chạy trong worktree, không ở checkout chính.
- File log task (`documentation/plan-tasks/...`, `documentation/jira-tasks/...`) ghi ở **checkout chính**, không vào worktree.
- Không commit code lên checkout chính. Không `git add/commit/push` code khi người dùng chưa cho phép (docs: mục "Docs của task").
- Ghi vào log: đường dẫn worktree, tên nhánh, base branch.

## Xong task

### Trường hợp mặc định (Jira task / repo có nhánh dev bảo vệ, đi qua PR)

Không merge local vào nhánh bảo vệ (`dev`, `dev-*`, `master*`, `hotfix`, `release*`).

1. Khi người dùng cho phép: push nhánh task, tạo PR theo `git-conventions` (mặc định bằng script PR của dự án).
2. Ngay sau push thành công, nếu dự án có skill `fast-build` (`ai-project/skills/fast-build/SKILL.md`) và `add-migration` (`ai-project/skills/add-migration/SKILL.md`): gỡ worktree và nhánh `fast-build-<task>`, `migration-<task>` bằng `Stop-FastBuild.ps1`.
3. Gỡ worktree sạch: `git -C <git-root> worktree remove <path>` (không `--force` trừ mục dưới; giữ branch local/remote để xử lý review comment).

### Trường hợp merge local (chỉ khi nhánh đích không bảo vệ và người dùng yêu cầu)

1. `git -C <git-root> checkout <base>` rồi `git -C <git-root> merge <branch>` (`--ff-only` khi fast-forward được).
2. Dọn `fast-build-<task>` / `migration-<task>` nếu có; `git -C <git-root> worktree remove <path>`; `git -C <git-root> branch -d <branch>`.

## Gỡ worktree sạch (kể cả khi chưa tạo PR hay chưa Done)

Gỡ mọi worktree không còn thay đổi chưa commit, bất kể status log Jira và đã push hay chưa; không cần chờ merge.

1. Điều kiện: `git status --short` sạch, trừ file do build/editor sinh mà `ai-project/workspace.md` liệt kê là bỏ qua (ví dụ `?? .vscode/`). Chưa push không chặn: commit còn trên branch local (ghi chú "chưa push" khi báo cáo). Thay đổi chưa commit khác thì giữ lại.
2. Gỡ bằng `git -C <git-root> worktree remove <path>`. Chỉ thêm `--force` khi mọi dòng status còn lại đều là file bỏ qua ở trên. Không `--force` cho thay đổi khác; không xoá branch, không prune khi chưa kiểm tra. Branch giữ nguyên ở local và remote.
3. Cần sửa tiếp PR (review comment, conflict): `git -C <git-root> worktree add <path> <branch>`.
4. Log Jira: `PR pending` = PR đã tạo, chờ review/merge. Chưa tạo PR thì ghi rõ (ví dụ `chờ tạo PR`); chỉ để ghi chú, không chặn gỡ.
5. Gỡ worktree không đổi status task: `Done` chỉ ghi khi nhánh đã merge vào nhánh dev của repo.

Routine `cleanup-worktree-weekday` áp dụng cùng quy tắc.

## Kiểm tra lại trước khi báo cáo

- `git -C <git-root> status --short` sạch, trừ thay đổi không liên quan của người dùng (giữ nguyên, không xoá).
- Worktree đã gỡ. Nếu `git worktree remove` lỗi: giữ nguyên, ghi lỗi, không xoá tay thư mục.
- Task bỏ dở: ghi rõ trong log để dọn sau; không để worktree mồ côi.
