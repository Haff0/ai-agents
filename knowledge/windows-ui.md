# Windows UI

## K-windows-ui-001 · Chụp và giữ lớp phủ topmost
- Điều cần biết: `BitBlt` từ DC màn hình với `SRCCOPY|CAPTUREBLT` chụp được cả bề mặt vẽ bằng DirectComposition. Cửa sổ topmost khác gọi `SetWindowPos(HWND_TOPMOST)` khi vẽ lại sẽ đè lên lớp phủ topmost của mình, nên lớp phủ phải được nâng lại định kỳ.
- Khi nào dùng: drag ghost, chụp cửa sổ overlay, layered window bị che, chụp màn hình DirectComposition.
- Bằng chứng: thử thật trên Windows 11 ngày 2026-12-29 (ảnh chụp lớp kéo và bóng mờ bị đè cho tới khi nâng lại theo timer).
- Độ tin cậy: suy luận
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-31
