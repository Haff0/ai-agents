# Ghi chú bàn giao: hiện trạng worktree

Ngày kiểm tra: 2026-10-09. Phạm vi: thư mục `C:\Users\user\source\repos\Claude\worktree`.

## Hiện trạng đã kiểm tra

Thư mục `worktree` có bốn checkout:

- `dep-308-membership`
- `dep-308-ticketing`
- `RAIL-1099`
- `YT-2558-merge-dev-generic-ticket`

Mỗi checkout có file `.git` dạng text trỏ về metadata của worktree nằm trong repo `Codex`, không phải trong thư mục `Claude`:

- `dep-308-membership` trỏ tới `Codex\Membership\.git\worktrees\dep-308-membership`
- `dep-308-ticketing`, `RAIL-1099`, `YT-2558-merge-dev-generic-ticket` trỏ tới `Codex\Ticketing\.git\worktrees\<tên>`

Đã xác nhận các thư mục metadata tương ứng vẫn còn tồn tại trong `Codex`:

- `Codex\Membership\.git\worktrees\`: có `dep-308-membership`, `ys-12398-membership`
- `Codex\Ticketing\.git\worktrees\`: có `dep-308-ticketing`, `p18957`, `p18957c`, `pr19103-conflict`, `RAIL-1099`, `YT-2558-merge-dev-generic-ticket`

Đã kiểm tra thêm bằng cách liệt kê thư mục: `RAIL-1099` không có thư mục `Scripts`, còn `dep-308-ticketing` có `Scripts`.

Chưa xác nhận được: nội dung file `gitdir` bên trong các thư mục metadata trong `Codex` (có trỏ ngược đúng về checkout trong `Claude\worktree` hay không), trạng thái `git status`, và nhánh đang checkout. Lý do là thư mục `Codex` chưa được kết nối với phiên này, và phiên không chạy được lệnh git trên máy của bạn.

Lưu ý khác: `AGENTS.md` liệt kê các git root là `Membership`, `Ticketing`, `Stock` và `Test\PostmanTest\PostmanPlaywrightRunner`. Repo `Codex` không có trong danh sách này, nhưng toàn bộ worktree đang trỏ sang đó. Nên quyết định xem `Codex` có được coi là git root hợp lệ hay không.

## Lệnh cần chạy để sửa liên kết worktree

Chỉ chạy nếu `git worktree list` trong repo `Codex` báo worktree bị "prunable" hoặc không tìm thấy đường dẫn. Chạy trong PowerShell:

```powershell
git -C "C:\Users\user\source\repos\Codex\Membership" worktree repair "C:\Users\user\source\repos\Claude\worktree\dep-308-membership"

git -C "C:\Users\user\source\repos\Codex\Ticketing" worktree repair "C:\Users\user\source\repos\Claude\worktree\dep-308-ticketing" "C:\Users\user\source\repos\Claude\worktree\RAIL-1099" "C:\Users\user\source\repos\Claude\worktree\YT-2558-merge-dev-generic-ticket"
```

Sau đó kiểm tra:

```powershell
git -C "C:\Users\user\source\repos\Codex\Ticketing" worktree list
git -C "C:\Users\user\source\repos\Codex\Membership" worktree list
git -C "C:\Users\user\source\repos\Claude\worktree\RAIL-1099" status --short
```

Không chạy `git worktree prune` cho đến khi đã xác nhận từng worktree, vì prune xóa metadata và có thể làm mất liên kết của các checkout còn đang dùng.

## Việc còn lại

1. Chạy `git worktree list` và `git status --short` ở từng checkout để xác nhận trạng thái thật.
2. Quyết định có giữ `Codex` làm nguồn worktree hay chuyển các checkout về repo trong `Claude`, rồi cập nhật `AGENTS.md`.
3. Xác nhận `RAIL-1099` không có `Scripts` (khác với `dep-308-ticketing`) là chủ đích hay do thiếu checkout.
