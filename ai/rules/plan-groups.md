# Quy tắc: xếp plan vào đúng nhóm tiến độ sau mỗi lần làm plan

> Paths in angle brackets such as `<plans-dir>` are project settings; resolve them from [ai/project.json](../project.json).

## Phạm vi

- Áp dụng cho mọi AI, mọi task có đọc-ghi plan trong `<plans-dir>/` (tạo plan, làm phase, đóng plan, đổi trạng thái hay dòng `Nghiệm thu`).
- Task chỉ đọc/nghiên cứu, không sửa file nào, không chạy bước `--apply`; chỉ báo plan sai nhóm nếu thấy.

## Bắt buộc

- `AGENTS.md` của workspace này cấm subagent khi người dùng chưa yêu cầu rõ và không có ngoại lệ thường trực. Vì vậy AI chính **tự chạy** `python ai/tools/plan-groups.py --check` (rồi `--apply` nếu báo sai nhóm) ngay trong lượt, không dùng subagent, và ghi kết quả vào log. Chỉ khi người dùng cho phép dùng subagent thì mới làm theo cách nền mô tả ở các dòng dưới.
- Trước khi kết thúc task có đụng plan (bước bàn giao), AI chính stage đúng file của task (`git add` từng file, không `git add -A`) rồi **khởi chạy một subagent ở chế độ nền** và **không chờ nó**: AI chính tiếp tục hoàn tất bàn giao (log, tóm tắt) ngay. Subagent chạy từ gốc repo `python ai/tools/plan-groups.py --check`; nếu báo sai nhóm thì chạy tiếp `python ai/tools/plan-groups.py --apply`. Subagent không sửa file nào khác, không đọc plan, không bình luận.
- Vì `--apply` có thể chuyển thư mục plan, sau khi khởi chạy subagent AI chính **không sửa thêm file nào trong thư mục plan** của task (nếu cần sửa, làm trước khi khởi chạy). Log của task nằm trong `<plan-tasks-dir>/` nên không bị chuyển; ghi dòng "plan-groups: đang chạy nền" vào log trước khi kết thúc lượt.
- Subagent chỉ trả về **nguyên văn đầu ra của script** (các dòng `--check`, và dòng tóm tắt/`done` của `--apply` nếu có) cùng danh sách `git status --short` các đường dẫn đã đổi. Khi thông báo hoàn tất của subagent đến, AI chính chỉ **xuất lại kết quả đó**, không diễn giải thêm, và bổ sung vào log: kết quả `--check`, plan đã chuyển với đường dẫn mới, cùng hàng của task trong `<plan-tasks-dir>/README.md`. Không poll, không chờ trong lúc subagent chạy.
- Chạy script này không phải build/test nên không vi phạm `build-test.md`.
- Khi tự đặt `Trạng thái: done`, ghi rõ trong dòng trạng thái còn gì chưa nghiệm thu thật (hoặc thêm dòng `- **Nghiệm thu:** đã nghiệm thu | chưa nghiệm thu`); công cụ dựa vào đó để chọn giữa `done-verified` và `done-unverified`.
- Chỉ chuyển plan của task; không chuyển hàng loạt plan khác trừ khi `--check` báo chúng sai nhóm do chính thay đổi này.
