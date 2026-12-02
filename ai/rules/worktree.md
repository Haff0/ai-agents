# Quy tắc: luôn thực hiện task trong git worktree

> Mọi lệnh `git ...` trong file này chạy qua git gateway, không gọi `git` trực tiếp: `ai/rules/git-gateway.md`.

## Khi nào áp dụng

- Mọi task có sửa file (plan trong `documentation/plans/`, Jira task, hoặc việc trực tiếp được yêu cầu) đều thực hiện trong một git worktree riêng.
- Không sửa code trực tiếp trong checkout chính của repo.
- Không cần worktree trong hai trường hợp: task chỉ đọc/nghiên cứu, không sửa file nào; và phần sửa trong `<docs-dir>/` (mục "Docs của task").

## Vị trí

- `worktree\wt-<Repo>\<slug>` trong workspace. `<Repo>` là một tên trong `repos` của `ai/project.json`. `<git-root>` (checkout chính của repo) là `<reposDir>\<Repo>` trong workspace (`reposDir` trong `ai/project.json`, mặc định `src`); đường dẫn `worktree\...` tính từ thư mục gốc workspace.
- `<slug>` là tên task dạng kebab-case: `abc-123-filter-by-date`.
- Checkout phải nằm đúng thư mục `wt-<Repo>` của repo đó, không trộn giữa các repo.
- `worktree/` đã có trong `.gitignore` của workspace — không được commit thư mục này.
- Không để checkout ở `.claude\worktrees\`: đó chỉ là đường dẫn mặc định của công cụ `EnterWorktree`, và routine `cleanup-worktree-weekday` không quét thư mục đó.

### Khi phiên nền bắt buộc `EnterWorktree`

Phiên nền (background) từ chối sửa file ở checkout chính cho tới khi vào một worktree. Đừng gọi `EnterWorktree` theo tên (nó tạo ở `.claude\worktrees\`). Làm theo thứ tự:

1. Tạo checkout đúng chỗ bằng `git -C <git-root> worktree add <workspace>\worktree\wt-<Repo>\<slug> -b <branch> <base>` (xem mục "Tạo worktree").
2. Vào bằng `EnterWorktree` với tham số `path` trỏ tới thư mục vừa tạo.
3. Kiểm tra `rev-parse --show-toplevel`, `branch --show-current`, `status --short`, `remote -v`.

## Tạo worktree

1. `git -C <git-root> fetch origin`
2. Cập nhật base branch: `git -C <git-root> pull --ff-only origin <base>` — base là nhánh dev của đúng repo, lấy từ `devBranch` trong `ai-project/repos.json` (không giả định `origin/dev`; xem `ai-project/workspace.md` và L-005 trong `documentation/lessons/LESSONS.md`).
3. `git -C <git-root> worktree add <path> -b <branch> <base>`
   - Nhánh của plan: `plan/<plan-id>` (`<plan-id>` dạng `NNN-ten-plan`), mặc định của `New-TaskWorktree.ps1 -Plan <plan-id>`.
   - Nhánh của Jira task: theo skill `git-conventions` (`<type>/<KEY>-<Short-description>`); task FE bỏ qua skill này.
4. Kiểm tra checkout vừa tạo — bắt buộc, không bỏ qua (có thể chạy gọn trong 1 lệnh `pwsh -NoProfile -File ai/tools/Get-RepoSnapshot.ps1 -Path <path>`):
   - `git -C <path> rev-parse --show-toplevel`
   - `git -C <path> branch --show-current`
   - `git -C <path> status --short`
   - `git -C <path> remote -v`

   Sự hiện diện của `.git` không đủ để chứng minh checkout dùng được. Repo có cấu hình `sparseExcludePatterns` trong `ai-project/repos.json` (ví dụ loại `BoApi/Entities/Migrations/` cũ) sẽ được `New-TaskWorktree.ps1` áp dụng sparse-checkout mặc định; truyền `-FullCheckout` nếu task cần thao tác trực tiếp với file bị loại trừ.

## Docs của task (luôn trên `main`)

Người dùng đã cho phép thường trực việc sửa, commit và push mọi file trong `<docs-dir>/` (log, plan, research, evidence, bảng theo dõi...) lên `origin/main` của repo gốc, trong cùng task. Không hỏi lại, không tạo worktree cho các file này.

- Sửa trực tiếp ở checkout chính đang ở `main`. Nếu đang ở nhánh khác, không tự đổi nhánh: báo người dùng.
- Publish bằng `ai/tools/Finish-Task.ps1` (cho task có log) hoặc `ai/tools/Publish-Docs.ps1 -Paths <file...> -Message <msg>`. Chỉ đưa file của task, không `git add -A`, không `--force`.
- Phạm vi chỉ là `<docs-dir>/`. Code, test, script, cấu hình và migration vẫn theo các mục khác của file này.
- Tài liệu lỡ nằm trong worktree (ví dụ phiên nền) thì đưa phần `<docs-dir>/` về `main` rồi publish; không merge nguyên nhánh code.
- Push lỗi thì ghi nguyên văn lỗi vào log và báo, không nói là đã push.

## Trong khi làm task

- Mọi sửa file, build, test, format và commit của task nằm trong worktree đó. Khi nào được build/test: chỉ theo `ai/rules/build-test.md`; khi được chạy thì chạy trong worktree, không chạy ở checkout chính.
- File log của task (`documentation/plan-tasks/...`, `documentation/jira-tasks/...`) ghi ở **checkout chính**, không đưa vào worktree.
- Không commit code trực tiếp lên checkout chính.
- Không `git add/commit/push` code nếu chưa được người dùng cho phép (docs: mục "Docs của task").
- Ghi vào log task: đường dẫn worktree, tên nhánh, base branch.

## Xong task

### Trường hợp mặc định (Jira task / repo có nhánh dev bảo vệ, đi qua PR)

Không merge local vào nhánh bảo vệ (`dev`, `dev-*`, `master*`, `hotfix`, `release*`).

1. Khi người dùng cho phép: push nhánh task và tạo PR theo skill `git-conventions` (mặc định bằng script PR của dự án).
2. Ngay sau khi push thành công, nếu dự án có skill `fast-build` (`ai-project/skills/fast-build/SKILL.md`) và `add-migration` (`ai-project/skills/add-migration/SKILL.md`) thì gỡ luôn worktree và nhánh `fast-build-<task>`, `migration-<task>` bằng `Stop-FastBuild.ps1`.
3. Gỡ worktree sạch của task: `git -C <git-root> worktree remove <path>` (không `--force` trừ trường hợp ở mục bên dưới; giữ nguyên branch local/remote để xử lý review comment nếu cần).

### Trường hợp merge local (chỉ khi nhánh đích không bị bảo vệ và người dùng yêu cầu merge local)

1. `git -C <git-root> checkout <base>` rồi `git -C <git-root> merge <branch>` (dùng `--ff-only` khi fast-forward được).
2. Dọn `fast-build-<task>` / `migration-<task>` nếu có, gỡ worktree `git -C <git-root> worktree remove <path>`, rồi xoá nhánh local đã merge `git -C <git-root> branch -d <branch>`.

## Gỡ worktree sạch (kể cả khi chưa tạo PR hay chưa Done)

Mọi worktree không còn thay đổi chưa commit đều được gỡ, bất kể status của log Jira (Done, PR pending, Verifying, Implementing, Researching...) và bất kể đã push hay chưa. Không cần chờ PR được merge. Cụ thể:

1. Điều kiện bắt buộc: `git status --short` sạch (bỏ qua các file do build/editor tự sinh mà `ai-project/workspace.md` liệt kê là bỏ qua, ví dụ `?? .vscode/`). Chưa push KHÔNG chặn việc gỡ: commit vẫn còn trên branch local vì gỡ worktree không xoá branch (ghi chú "chưa push" khi báo cáo). Còn thay đổi chưa commit khác thì giữ lại.
2. Gỡ bằng `git -C <git-root> worktree remove <path>`; chỉ thêm `--force` khi mọi dòng status còn lại đều là hai loại file bỏ qua ở trên (git từ chối gỡ nếu còn file đó). Không `--force` cho bất kỳ thay đổi nào khác; không xoá branch, không prune khi chưa kiểm tra. Branch giữ nguyên trên local và remote để sửa PR về sau.
3. Cần sửa tiếp PR (review comment, conflict) thì tạo lại worktree từ branch đó: `git -C <git-root> worktree add <path> <branch>`.
4. Trong log Jira của task, status `PR pending` nghĩa là PR đã được tạo và đang chờ review/merge. Chưa tạo PR thì ghi rõ (ví dụ `chờ tạo PR`); việc này chỉ để ghi chú, không còn chặn gỡ worktree.
5. Việc gỡ worktree không đổi status của task: `Done` vẫn chỉ ghi khi nhánh đã merge vào nhánh dev của repo.

Routine `cleanup-worktree-weekday` áp dụng cùng quy tắc này.

## Kiểm tra lại trước khi báo cáo

- `git -C <git-root> status --short` sạch, trừ thay đổi không liên quan của người dùng (giữ nguyên, không xoá).
- Worktree đã bị gỡ. Nếu `git worktree remove` báo lỗi thì giữ nguyên và ghi lỗi, không xoá tay thư mục.
- Nếu task bị bỏ dở, ghi rõ trong log để dọn sau; không để worktree mồ côi.
