# Quy tắc: bản tổng quan khách hàng đi cùng plan

> Paths in angle brackets such as `<plans-dir>`, `<project>` and `<repo>` are project settings; resolve them from [ai/project.json](../project.json).

- Khi tạo `<plans-dir>/<group>/NNN-slug/NNN-slug.md`, luôn tạo cùng lúc bản tổng quan `<plans-dir>/<group>/NNN-slug/overview.md` theo skill [plan-customer-overview](../skills/plan-customer-overview/SKILL.md). Không cần người dùng yêu cầu xuất riêng.
- Khi được phép sửa một plan hiện có, tạo bản tổng quan còn thiếu hoặc đồng bộ bản đã có trước khi bàn giao. Áp dụng cả khi làm task thay đổi phase, DoD, trạng thái hoặc bằng chứng kiểm chứng. Không tạo lại hàng loạt các plan không thuộc task.
- Đọc/review thuần tuý vẫn chỉ đọc: báo bản tổng quan thiếu hoặc lỗi thời, không tự ghi file.
- Plan chi tiết là nguồn chuẩn về phạm vi và triển khai. Bản tổng quan giải thích giá trị, cách sử dụng, điều kiện/giới hạn và bằng chứng bằng tiếng Việt dễ hiểu; không thay đổi quy trình task, quyền phê duyệt, quy tắc diagram hay quyền chạy build/test.
- Giữ nguyên trạng thái plan, đồng thời nói rõ khả năng nào là dự kiến và phần nào đã có bằng chứng. `done` không có nghĩa đã nghiệm thu môi trường thực tế.
- Plan và bản tổng quan liên kết hai chiều; cập nhật danh mục `<plans-dir>/overviews/README.md` cùng lần thay đổi. Chỉ kết thúc bàn giao khi cặp tài liệu khớp nhau, hoặc đã nêu rõ phần chưa xác minh.
- Khi tạo/sửa tổng quan, skill phải áp dụng `docs-author` và `AI_DOCUMENTATION_PLAYBOOK.md`: khảo sát trước khi viết, chọn phương pháp theo nhu cầu, giữ điều kiện/cảnh báo sát nội dung, dùng callout có nhãn và ghi kết quả đối chiếu checklist vào log. Dùng template không tự chứng minh đã tuân thủ playbook.
