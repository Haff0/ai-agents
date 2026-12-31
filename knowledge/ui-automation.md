# UI Automation

## K-ui-automation-001 · Phím Esc toàn cục khi test giao diện có thể dừng agent
- Điều cần biết: Script thử giao diện gửi Esc toàn cục (`keybd_event`, `SendKeys`) khi cửa sổ app của agent đang ở trước thì phím đến app đó và có thể dừng lệnh đang chạy. Gửi phím bằng `PostMessageW` tới đúng cửa sổ đang thử, hoặc kiểm cửa sổ ở trước rồi mới bấm.
- Khi nào dùng: tự động hoá chuột phím để thử app desktop, lệnh bị interrupted không rõ lý do.
- Bằng chứng: hai lần lệnh bị dừng đúng ở script có Esc toàn cục; chưa tái lập có kiểm soát.
- Độ tin cậy: suy luận
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-31

## K-ui-automation-002 · Đọc đoạn đang chọn của app khác bằng TextPattern
- Điều cần biết: UI Automation `TextPattern` cho đọc đoạn đang chọn và toạ độ của nó (`GetSelection`, `GetBoundingRectangles`) trong Notepad (Windows 11) và textarea trên Edge; WPS Office khi xem `.rtf` không có `TextPattern`.
- Khi nào dùng: đọc văn bản đang chọn của app khác trên Windows.
- Bằng chứng: thử bằng script `System.Windows.Automation` trên từng app, 2026-12-29.
- Độ tin cậy: suy luận
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-31
