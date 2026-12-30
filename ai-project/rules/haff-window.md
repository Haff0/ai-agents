# Haff-Window: ghi log, kiểm chứng và lỗi đã gặp

Áp dụng cho `src/Haff-Window` và `worktree/wt-Haff-Window/`. Đọc trước khi sửa code (L-013).

Đây là dự án cá nhân, không thuộc công việc Jira: không thêm repo này vào skill hay quy ước của task Jira (`git-conventions`, phần Jira của `workspace.md`).

## Vẽ và chuyển động: Windows Composition

Quy tắc của người dùng (2026-12-29): "Dự án này sau này nếu sử dụng được windows composition thì dùng, không dùng được phải báo tôi".

- Vẽ hoặc làm chuyển động bất cứ thứ gì (cửa sổ, thẻ, lớp kéo thả, hiệu ứng): dùng `Windows.UI.Composition` khi dùng được. Xem `crates/compose` trước và mở rộng ở đó.
- Không dùng được: báo người dùng và nói rõ vì sao. Không im lặng chọn cách khác (GDI, `UpdateLayeredWindow`, `WM_TIMER`...).
- Đã xảy ra (2026-12-29): lớp kéo thả mới (`crates/platform/src/grab.rs`) làm bằng cửa sổ layered GDI và `WM_TIMER` mà không báo.

## Tránh chép logic

Đã xảy ra (người dùng review ngày 2026-12-29): cờ tắt hiệu ứng, hẹn giờ, cắt tiêu đề, thư mục `CODEX_HOME` bị chép nhiều bản rồi lệch nhau.

- Trước khi viết tính năng: tìm logic sẵn có trong cả `crates/`, theo cả hằng số, hàm Windows và biến môi trường chứ không chỉ theo tên hàm; có rồi thì gọi lại.
- Cần cùng logic lần thứ hai: tách thành một hàm chung cho cả hai chỗ gọi. Phần không gọi Windows đặt ở `crates/core`.
- Sửa một lỗi: tìm mọi chỗ cùng logic và sửa hết; chỗ không sửa thì nêu `path:line` và lý do trong câu trả lời và log.
- `crates/core/tests/single_source.rs` (chạy cùng `cargo test --workspace`) đỏ: gom logic về một chỗ. Không thêm ngoại lệ hay nới test khi người dùng chưa đồng ý.

## Ghi log

Mọi thay đổi code đều có log, kể cả sửa nhỏ giao thẳng trong chat. Log không cần ticket Jira: key `HW-<n>` là key đang dùng trong commit của repo này.

| Loại việc | Thư mục log |
|---|---|
| Có key `HW-<n>` | `documentation/haff-window/tasks/hw-<n>/log.md` |
| Theo plan | `documentation/plan-tasks/jt-Haff-Window/<plan-id>/log.md` |

- Script log của workspace chỉ có loại `plan`, `jira`, `review`, nên log `HW-<n>` viết tay: chép mẫu `ai/tools/templates/task-log.md`, thêm một dòng vào `documentation/haff-window/tasks/README.md`. Không dùng `New-TaskLog.ps1 -Source jira` hay `Finish-Task.ps1` cho log này.
- Đã có `log.md` thì ghi nối vào cuối. Định dạng entry theo skill `task-workflow`.
- Log plan: ghi vào thư mục đã có (plan 080). `New-TaskLog.ps1 -Source plan` tạo log mới dưới `jt-<project>` của workspace, không phải `jt-Haff-Window`.
- Kết thúc mốc việc: cập nhật `Status` trong README, rồi `ai/tools/Publish-Docs.ps1 -Paths documentation/haff-window/tasks -Message "docs(haff): HW-<n> ..."`. File `log.md` nằm trong `.gitignore` nên chỉ ở máy này; README thì được push.
- Sửa một lỗi thì log ghi đủ nguyên nhân, test tái hiện và chỗ đã sửa. Lỗi có thể lặp lại thì thêm một mục vào "Lỗi đã gặp" bên dưới.

## Commit và branch

Git gateway kiểm định dạng ở mọi repo trong `src/` (`ai-project/git-policy.json`), kể cả repo cá nhân: `bugfix: HW-1 <mô tả>`, branch `bugfix/HW-1-<mo-ta>`. `fix:` bị từ chối. Base là `main` (`repos.json`).

## Build và test

Repo Rust, không dùng `fast-build`: chạy trong worktree của task (`ai/rules/build-test.md`), qua `ai/tools/Invoke-Quiet.ps1`.

```powershell
cargo test --workspace
```

```powershell
cargo clippy --workspace --all-targets -- -D warnings
```

```powershell
cargo fmt --check
```

Bản chạy hằng ngày là `target\release\haff.exe` (`cargo build --release -p haff-shell`). Chạy hoặc khởi động lại app phải hỏi trước.

## Lỗi đã gặp

### Chuột không tới được các dòng cuối của menu Start (2026-12-29, `0c3e50f`)

`choosing()` trong `crates/shell/src/state.rs` chỉ nhận `VISIBLE` dòng, trong khi lưới app ghim đứng phía trên các dòng đó. Bàn phím vẫn chạy nên lỗi khó thấy.

Khi đổi bố cục panel: `view()` (dòng được vẽ), `View::choice_line` (toạ độ ra dòng) và `choosing()` (dòng được nhận) phải khớp nhau. Có test cho chuột ở dòng cuối: `pointing_reaches_the_last_row_of_start_below_the_pins`.

### Sửa xong nhưng app đang chạy không đổi (2026-12-29)

`haff.exe` đang chạy được build từ một worktree khác có thay đổi chưa commit, nên bản sửa đã merge vào `main` không xuất hiện.

Trước khi báo "đã sửa" hoặc nhờ người dùng thử, xem exe nào đang chạy:

```powershell
Get-Process haff -ErrorAction SilentlyContinue | Select-Object Id, Path, StartTime
```

Đường dẫn không chứa bản sửa thì nói rõ trong câu trả lời. Không đụng worktree đó, không dừng app khi chưa được đồng ý.

### Thẻ AI nổi cao hơn thanh ghim 54 px (2026-12-29)

Thẻ tự tính chỗ đứng trên thanh đáy, không trừ phần work area đã chừa cho thanh ghim (`dock::reserved_bottom`), trong khi panel và popup đã trừ.

Cửa sổ, thẻ hay popup mới đứng trên thanh đáy lấy khoảng nâng từ `dock::bar_lift(scale)` (`crates/platform/src/dock.rs`), không tự lấy `bar::HEIGHT + bar::FLOAT` làm khoảng cách tới đáy work area. Thử cả khi thanh được ghim và không ghim.

### Khởi động hiện bảng đen (2026-12-30, HW-4)

`haff.exe` từng là chương trình console. Giờ nó không có console riêng (`windows_subsystem = "windows"`): `println!` khi chạy shell không hiện ở đâu, điều cần giữ lại thì ghi `journal.log`; chương trình console Haff gọi (`shutdown.exe`, `taskkill`, CLI của AI) phải có `NO_WINDOW`, không thì nó tự mở bảng đen.

### `clippy` và `fmt` đỏ sẵn (tạm thời, kiểm lại trước)

Tại `0c3e50f` (2026-12-29):

- `cargo clippy ... -D warnings`: lỗi `type_complexity` ở `crates/platform/src/dock.rs:32`. Cargo dừng ở lỗi đầu nên có thể còn lỗi khác.
- `cargo fmt --check`: lệch ở `compose/src/arc.rs`; `platform/src/dock.rs`, `keys.rs`, `switcher.rs`, `system.rs`, `window.rs`; `shell/src/main.rs`, `state.rs`, `switcher.rs`.

Không tự sửa các chỗ này khi task không yêu cầu. So với base để chắc thay đổi của mình không thêm lỗi, và không chạy `cargo fmt` cho cả repo trong một task sửa lỗi.

**Recheck:** chạy hai lệnh trên ở worktree mới cắt từ `main`; sạch thì xoá mục này.
