# Quy tắc: worktree

> Paths in angle brackets such as `<plans-dir>`, `<worktrees-dir>`, `<project>` and `<repo>` are project settings; resolve them from [ai/project.json](../project.json).

## Khi nào áp dụng

- Mặc định, mọi task có sửa file đều thực hiện trong một git worktree riêng, trừ phạm vi được quy tắc thường trực cho phép (xem "Chính sách riêng của project").
- Không sửa code trực tiếp trong checkout chính của repo.
- Task chỉ đọc/nghiên cứu, không sửa file nào, không cần worktree.

## Chính sách riêng của project

Đọc file có đường dẫn ở khoá `worktreePolicy` trong `ai/project.json` (nếu có) trước khi chọn checkout. File đó định nghĩa phần riêng của project: tên thư mục `wt-<Repo>`, đặt tên nhánh, base branch của từng repo, cách xử lý phiên nền bắt buộc `EnterWorktree`, và các quy tắc thường trực (ví dụ tài liệu luôn làm trực tiếp trên `main` và luôn push). Không có file đó thì không có ngoại lệ: mọi sửa đổi file đều đi qua worktree. Ngoại lệ chỉ có hiệu lực khi nằm trong file chính sách; không suy ra từ nơi khác.

## Vị trí

- `<worktrees-dir>\wt-<Repo>\<slug>` trong workspace. `<Repo>` là tên thư mục repo (`project` và `repos` trong `ai/project.json`).
- `<slug>` là tên task dạng kebab-case.
- Checkout phải nằm đúng thư mục `wt-<Repo>` của repo đó, không trộn giữa các repo.
- `<worktrees-dir>` phải nằm trong `.gitignore` — không được commit thư mục này.
- Không để checkout ở `.claude\worktrees\`: đó chỉ là đường dẫn mặc định của công cụ `EnterWorktree`, và các routine dọn dẹp không quét thư mục đó.

### Khi phiên nền bắt buộc `EnterWorktree`

Phiên nền (background) từ chối sửa file ở checkout chính cho tới khi vào một worktree. Đừng gọi `EnterWorktree` theo tên (nó tạo ở `.claude\worktrees\`). Làm theo thứ tự:

1. Tạo checkout đúng chỗ bằng `git worktree add <worktrees-dir>\wt-<Repo>\<slug> -b <branch> <base>` (xem mục "Tạo worktree").
2. Vào bằng `EnterWorktree` với tham số `path` trỏ tới thư mục vừa tạo.
3. Kiểm tra `rev-parse --show-toplevel`, `branch --show-current`, `status --short`, `remote -v`.

## Tạo worktree

1. `git -C <git-root> fetch origin`
2. Cập nhật base branch: `git -C <git-root> pull --ff-only origin <base>` — base theo chính sách của project (mặc định `main`).
3. `git -C <git-root> worktree add <path> -b <branch>`; tên nhánh theo chính sách của project.
4. Kiểm tra checkout vừa tạo — bắt buộc, không bỏ qua:
   - `git -C <path> rev-parse --show-toplevel`
   - `git -C <path> branch --show-current`
   - `git -C <path> status --short`
   - `git -C <path> remote -v`

   Sự hiện diện của `.git` không đủ để chứng minh checkout dùng được.

## Trong khi làm task

- Mọi sửa file, build, test, format và commit của task nằm trong worktree đó. Lệnh build/test chạy trong worktree, không chạy ở checkout chính.
- File log của task (`<plan-tasks-dir>/...`, `<jira-tasks-dir>/...`) ghi ở **checkout chính**, không đưa vào worktree.
- Không commit trực tiếp lên checkout chính ngoài phạm vi ngoại lệ trong chính sách của project.
- Ngoài quyền đã cấp trong chính sách, không `git add/commit/merge/push` nếu chưa được người dùng cho phép.
- Ghi vào log task: đường dẫn worktree, tên nhánh, base branch.

## Xong task

1. Khi đã được phép merge (gồm quyền thường trực trong chính sách), merge nhánh về base branch:
   - `git -C <git-root> checkout <base>`
   - `git -C <git-root> merge <branch>` (dùng `--ff-only` khi fast-forward được)
2. Push nếu người dùng cho phép.
3. Dọn worktree: `git -C <git-root> worktree remove <path>` — không `--force`, không xoá branch thủ công, không chạy `git worktree prune` khi chưa kiểm tra.
4. Xoá nhánh local đã merge: `git -C <git-root> branch -d <branch>`.

## Kiểm tra lại trước khi báo cáo

- `git -C <git-root> status --short` sạch, trừ thay đổi không liên quan của người dùng (giữ nguyên, không xoá).
- Worktree đã bị gỡ. Nếu `git worktree remove` báo lỗi thì giữ nguyên và ghi lỗi, không xoá tay thư mục.
- Nếu task bị bỏ dở, ghi rõ trong log để dọn sau; không để worktree mồ côi.
