# Git

## K-git-001 · Stash dùng chung giữa các worktree
- Điều cần biết: `git stash` dùng chung một stack (`refs/stash`) cho mọi worktree của cùng một repo. `git stash pop` ở worktree này có thể lấy nhầm mục của worktree hoặc session khác.
- Khi nào dùng: làm nhiều worktree hoặc nhiều session trên cùng repo và cần cất tạm thay đổi.
- Bằng chứng: https://git-scm.com/docs/git-stash
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-14

## K-git-002 · Xóa worktree và branch có kiểm tra an toàn
- Điều cần biết: `git worktree remove` từ chối xóa worktree còn file đã sửa hoặc file chưa theo dõi; phải commit hoặc restore trước, hoặc thêm `--force`. `git branch -d` chỉ xóa branch đã hợp nhất; `-D` bỏ qua kiểm tra này.
- Khi nào dùng: gỡ task worktree, hoặc xóa branch sau khi đẩy code lên remote.
- Bằng chứng: https://git-scm.com/docs/git-worktree ; https://git-scm.com/docs/git-branch
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-14
