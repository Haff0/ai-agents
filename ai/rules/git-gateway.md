# Quy tắc: mọi lệnh git đi qua gateway (mọi AI)

## Cách chạy git

- AI **không bao giờ gọi `git` trực tiếp**, kể cả lệnh chỉ đọc. Lệnh duy nhất:

  ```
  pwsh -NoProfile -File <workspace>/ai/tools/git/Invoke-Git.ps1 -C <thư mục repo> <lệnh git> [tham số]
  ```

- Dùng đường dẫn tuyệt đối tới `Invoke-Git.ps1` khi làm trong worktree. Phải chạy bằng `pwsh -File` (không gọi script trong phiên PowerShell, nếu không tham số `--` và `-n:5` bị đổi).
- Mọi rule, skill, agent khác viết `git ...` hoặc `git -C <path> ...` nghĩa là chạy đúng lệnh đó **qua gateway**.
- Script trong workspace không gọi `git`: dot-source `ai/tools/git/lib/GitGateway.ps1` (hoặc `ai/tools/lib/Common.ps1`) rồi dùng `Invoke-GatedGit -Root <repo> -GitArgs ...`; Python dùng `lib.plans.git(...)`.
- Gateway từ chối (exit 3, `[git-gateway] DENIED`) hoặc hook chặn (`[git-guard] BLOCKED`) thì **dừng và báo người dùng**. Không đổi cách viết lệnh để lách, không sửa gateway, hook, policy hay cấu hình git. Cần nới quy tắc thì nêu đúng thay đổi để người dùng tự sửa.

## Repo gốc theo yêu cầu ("push ai")

Explicit root request: a Git action (`pull`, `push`, `merge`, `commit`, `rebase`, `checkout`, `branch`, `status`, `fetch`, ...) combined with the word `ai` (e.g. "push ai") targets the workspace root repo, never `src/` or `worktree/`. Only then is the root-repo ignore rule of `AGENTS.md` lifted: run it with `git -C <ws>` (`<ws>` = the workspace root) through the gateway. Same safety as `Publish-RootRepo.ps1`: stay on `main`, no `--force`/`--no-verify`, no secret-like files, no attribution or body in commit messages; stop and report on conflict or failure.

## Gateway kiểm gì

Chỉ lệnh và tùy chọn trong danh sách cho phép mới chạy; tùy chọn lạ hoặc viết tắt bị từ chối. Chi tiết dự án (định dạng nhánh và commit, nhánh được bảo vệ, file cấm) nằm ở file `gitPolicyFile` trong `ai/project.json`; phần chung ở `ai/rules/git-guard-policy.json`.

Quy tắc đặt tên riêng cho từng repo (không bắt buộc) nằm ở `ai-project/tools/git/GitGateway.ps1`. Gateway chỉ chạy script này khi file tồn tại, và chỉ lấy lại định dạng nhánh và commit; nhánh được bảo vệ, file cấm và các lệnh bị từ chối không đổi được. Script lỗi thì lệnh bị chặn.

| Việc | Quy tắc |
|---|---|
| Luôn bị từ chối | push `--force`, `--delete`, `--mirror`, `--tags`, `--no-verify`; `reset --hard`; `clean`; `restore`/`checkout` file; `stash drop`/`clear`; tạo, xóa tag; sửa `config`, `remote`; `init`, `clone`, `gc`, `update-ref`, `submodule`; rebase tương tác |
| Repo trong `<repos-dir>/` | Không commit, rebase, merge không `--ff-only` trên nhánh bảo vệ; không push nhánh bảo vệ hay nhánh chỉ dùng cục bộ; nhánh mới đúng định dạng; worktree nằm trong `<worktrees-dir>/` |
| Commit | Truyền message bằng `-m`; đúng định dạng; không attribution; không body ngoài dòng `Related:`; không đưa file cấm vào `add`/`commit` |
| Push | Chỉ `origin`; kiểm lại message của mọi commit chưa có trên remote |
| Repo gốc workspace | Chỉ push `main`; message không quá 72 ký tự, không attribution |
| `worktree remove --force` | Chỉ khi mọi dòng status đều là file bỏ qua được |
| PR | Chỉ qua script PR của workspace; hook chặn `gh pr create/merge` và lệnh ghi vào API Bitbucket/GitHub |

Gateway ghi lệnh thay đổi và lệnh bị từ chối vào `%LOCALAPPDATA%\ai-git-gateway\<yyyy-MM>.jsonl`.

## Các lớp chặn

1. **Hook trước khi chạy lệnh** (`ai/hooks/git-guard-hook.ps1`): chặn lệnh shell gọi `git` (cả qua `bash -c`, `pwsh -Command`, `cmd /c`, `iex`, alias), script tự gọi `git`, và việc đổi biến môi trường đánh dấu phiên AI.
2. **Git hook dự phòng** (`ai/hooks/git/`, bật bằng `core.hooksPath`): từ chối mọi thay đổi ref và push của phiên AI không đi qua gateway. Người dùng gõ git trong terminal của mình không bị ảnh hưởng. Không chặn được lệnh chỉ đọc hay lệnh chỉ sửa file làm việc.

| AI | Cấu hình hook | Ghi chú |
|---|---|---|
| Claude | `.claude/settings.json` | |
| Codex | `.codex/hooks.json` | Phải trust một lần bằng `/hooks` trong Codex |
| Cursor | `.cursor/hooks.json` | `failClosed` |
| Copilot CLI | `.github/hooks/git-guard.json` | |
| Antigravity | `.agents/hooks.json` | |
| Gemini CLI | `.gemini/settings.json` | |
| opencode | `opencode.json` (rule `deny` cho `git *`) | Không chặn được `git` chạy bên trong lệnh bọc ngoài; còn lớp 2 |

Cài hoặc kiểm tra (**người dùng chạy**, hook chặn AI chạy script này): `pwsh -NoProfile -File ai/tools/git/Install-GitGuard.ps1 [-Action Status|Uninstall]`. Trừ file của Claude, các file cấu hình trên được sinh theo đường dẫn của máy và không commit.

Test: `pwsh -NoProfile -File ai/tools/tests/Test-GitGuard.ps1`.

## Giới hạn

- Đây là rào chắn, không phải ranh giới bảo mật: AI chạy cùng tài khoản Windows nên vẫn lách được nếu cố ý. Chỉ branch restriction trên Bitbucket/GitHub là không lách được.
- Hook cấp dự án chỉ được nạp khi phiên AI mở ở thư mục gốc workspace; phiên mở thẳng trong `<repos-dir>/` hoặc `<worktrees-dir>/` chỉ còn lớp 2.
- Lớp 2 nhận ra phiên AI qua biến môi trường. Mới xác nhận khi chạy thật với Claude; tên biến của các CLI khác lấy từ file cài đặt của chúng.
