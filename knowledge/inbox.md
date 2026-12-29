# Knowledge inbox

Hàng đợi do `ai/tools/Add-Knowledge.ps1` ghi; routine `daily-knowledge-distill` xử lý rồi xóa mục đã xong (lịch sử nằm trong git). Không sửa tay.

## KI-20261229-001
- Tier: general; Repo: -; Topic: claude-code
- Fact: Claude desktop (tab Code, auto mode): chỉ cần project settings có một rule ask hoặc deny cho Bash thì run_in_terminal hỏi quyền với mọi lệnh, kể cả lệnh không khớp; thêm allow không tắt được (issue còn mở).
- When: hộp thoại 'Allow Claude to run a command in your terminal', muốn auto allow lệnh terminal
- Evidence: https://github.com/anthropics/claude-code/issues/107177 (báo trên macOS; một comment báo trên Windows)
- Source: thread

## KI-20261229-002
- Tier: general; Repo: -; Topic: windows-ui
- Fact: BitBlt từ DC màn hình với SRCCOPY|CAPTUREBLT chụp được cả bề mặt vẽ bằng DirectComposition; cửa sổ topmost khác gọi SetWindowPos(HWND_TOPMOST) khi vẽ lại sẽ đè lên lớp phủ topmost của mình, nên lớp phủ phải được nâng lại định kỳ.
- When: drag ghost, chụp ảnh cửa sổ overlay, layered window bị che, DirectComposition screenshot
- Evidence: Thử thật trên Windows 11 ngày 2026-12-29: ảnh chụp lớp kéo đúng nội dung; bóng mờ bị cửa sổ vẽ lại đè lên cho tới khi nâng lại theo timer
- Source: thread

## KI-20261229-003
- Tier: general; Repo: -; Topic: ui-automation
- Fact: Script thử giao diện bấm Esc toàn cục (keybd_event, SendKeys) khi cửa sổ app của agent đang ở trước thì phím đến app đó và có thể tự dừng lệnh đang chạy của agent; chỉ gửi phím bằng PostMessageW tới đúng cửa sổ đang thử, hoặc kiểm cửa sổ ở trước rồi mới bấm.
- When: tự động hoá chuột phím để thử app desktop, lệnh bị interrupted không rõ lý do
- Evidence: unverified: hai lần lệnh bị dừng đúng ở script có Esc toàn cục; các lần chạy sau không gửi Esc toàn cục thì không bị dừng
- Source: thread

## KI-20261229-004
- Tier: general; Repo: -; Topic: ui-automation
- Fact: UI Automation TextPattern cho đọc đoạn đang chọn và toạ độ của nó trong Notepad (Windows 11) và textarea trên Edge; WPS Office (xem .rtf) không có TextPattern.
- When: đọc văn bản đang chọn của app khác trên Windows
- Evidence: thử bằng script System.Windows.Automation: GetSelection + GetBoundingRectangles trên từng app, 2026-12-29
- Source: thread
