# Quy tắc: xếp plan vào đúng nhóm tiến độ sau mỗi lần làm plan

> Paths in angle brackets such as `<plans-dir>` are project settings; resolve them from [ai/project.json](../project.json).

## Phạm vi

- Áp dụng cho mọi AI, mọi task có đọc-ghi plan trong `<plans-dir>/` (tạo plan, làm phase, đóng plan, đổi trạng thái hay dòng `Nghiệm thu`).
- Task chỉ đọc/nghiên cứu, không sửa file nào, không chạy bước `--apply`; chỉ báo plan sai nhóm nếu thấy.

## Bắt buộc

- Chính sách subagent nằm ở `ai/rules/agent-usage.md` (subagent dùng tùy ý, nhưng script này AI chính vẫn tự chạy). Vì vậy AI chính **tự chạy** `python ai/tools/plan-groups.py --check` (rồi `--apply` nếu báo sai nhóm) ngay trong lượt và ghi kết quả vào log. Khi bàn giao, `Finish-Task.ps1 -Source plan` (qua `Publish-Docs.ps1`) đã chạy bước này.
- Chỉ khi người dùng cho phép subagent cho việc này: stage đúng file của task (`git add` từng file, không `git add -A`), khởi chạy một subagent nền chạy `--check` (và `--apply` nếu cần), không chờ nó. Subagent chỉ trả về nguyên văn đầu ra của script cùng `git status --short` các đường dẫn đã đổi. Vì `--apply` có thể chuyển thư mục plan, AI chính không sửa thêm file nào trong thư mục plan của task sau khi khởi chạy, ghi "plan-groups: đang chạy nền" vào log trước khi kết thúc lượt, và khi có kết quả thì bổ sung vào log (kết quả `--check`, plan đã chuyển với đường dẫn mới, hàng của task trong `<plan-tasks-dir>/README.md`). Không poll.
- Chạy script này không phải build/test nên không vi phạm `build-test.md`.
- Khi tự đặt `Trạng thái: done`, ghi rõ trong dòng trạng thái còn gì chưa nghiệm thu thật (hoặc thêm dòng `- **Nghiệm thu:** đã nghiệm thu | chưa nghiệm thu`); công cụ dựa vào đó để chọn giữa `done-verified` và `done-unverified`.
- Chỉ chuyển plan của task; không chuyển hàng loạt plan khác trừ khi `--check` báo chúng sai nhóm do chính thay đổi này.
