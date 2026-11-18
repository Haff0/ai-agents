# Đối chiếu tổng quan khách hàng với playbook

Nguồn chuẩn: [docs-author](../../docs-author/SKILL.md) và [AI Documentation Playbook](../../docs-author/references/AI_DOCUMENTATION_PLAYBOOK.md). Đọc các mục được skill yêu cầu; bảng này chỉ ánh xạ vào bản tổng quan, không thay thế playbook.

## Trước khi viết

Trong log task, ghi đối tượng đọc, 3–7 câu hỏi thực tế, giả định nếu có và phương pháp được chọn. Mặc định dùng Progressive Disclosure cho review nhanh; không áp dụng đồng loạt mọi recipe. Lập danh sách thông tin phải giữ từ plan: điều kiện, dữ liệu vào/kết quả, lỗi/điểm dừng, giới hạn bảo mật/dữ liệu, chi phí, quyết định và bằng chứng. Mục không có nguồn phải ghi thiếu hoặc chưa xác minh; mục không áp dụng phải có lý do.

## Ánh xạ vào template và kiểm tra sau khi viết

| Yêu cầu nguồn | Chỗ thể hiện trong tổng quan | Cách đối chiếu bằng đọc tài liệu |
|---|---|---|
| §2 A–B: theo nhu cầu đọc, một việc chính | Mở đầu, các câu hỏi và catalog | Trang giúp khách hàng hiểu/đánh giá một plan; tiêu đề được điều chỉnh nếu câu hỏi mặc định không phù hợp. |
| §2 C.1–3, §3, Recipe 2: answer-first, thông tin chính trước | 2–4 câu đầu; lợi ích và luồng chính phía trước | Người đọc biết trang nói gì, khi nào cần đọc và lợi ích là dự kiến hay đã dùng được. |
| §2 B.4, §6: ngữ cảnh tại chỗ | Luồng sử dụng và điều kiện đặt sát bước | Có người bắt đầu, đầu vào/tiền điều kiện, kết quả và lỗi/điểm dừng có ảnh hưởng; không buộc mở nhiều file mới hiểu luồng. |
| §2 A.4, D.2, §3: không mất thông tin | Luồng, giới hạn và liên kết contract chuẩn | Đối chiếu từng mục trong inventory; contract chi tiết giữ ở nguồn, điều kiện quan trọng vẫn rõ ngay trên trang. |
| §2 C.6 và quy tắc callout của docs-author | Callout có chữ nhãn ngay cạnh nội dung | Không giấu cảnh báo/điều kiện bắt buộc; không dùng màu/in đậm thay nhãn, không bọc mọi đoạn trong callout. |
| §3: hiện trạng, dự kiến, giả định và truy vết | Bằng chứng; nguồn sát khả năng/giới hạn | Không suy từ `done` ra đã nghiệm thu; kết quả cũ có ngày/phạm vi và ghi chưa chạy lại; suy luận được gọi tên. |
| §6: lý do và trạng thái quyết định | Mục quyết định, link change log/ADR thật | Phân biệt đề xuất/đã chốt/chưa rõ; giữ lý do/đánh đổi đã có, không tự thêm quyết định hoặc hỏi lại điều đã chốt. |
| §2 B.3, C.5, D.1: điểm vào và nguồn chuẩn | Catalog, backlink, link gần ý, footer | Kiểm tra file và từng anchor; chủ tài liệu/ngày/phiên bản/phạm vi đọc có nguồn hoặc ghi chưa xác định. |
| §2 C.7, §6 và chuẩn Mermaid của repo | Sơ đồ khi thực sự cần và đã được phép | Nếu không tạo/sửa sơ đồ, ghi không áp dụng và lý do. Nếu có, kiểm tra source/nhãn/legend/index và ghi riêng việc render chưa được kiểm chứng. |
| §2 D.3, §6: ba nhu cầu của người đọc | Toàn trang và đường dẫn nguồn | Lần theo điểm bắt đầu, luồng sử dụng, lý do quyết định. Đây là walkthrough bằng đọc tài liệu, không phải kết quả thử với khách hàng. |
| §3, §6: giới hạn khẳng định | Nội dung và báo cáo bàn giao | Không lấy số từ/mức rút ngắn làm luật khoa học; không khẳng định render, runtime hay tăng tốc review khi chưa đo. |

Ghi kết quả từng hàng trong log bằng `Đã đối chiếu bằng đọc tài liệu`, `Không áp dụng — <lý do>` hoặc `Chưa xác minh — <thiếu gì>`, kèm vị trí chứng cứ. Không tự đánh dấu tất cả đạt vì đã dùng template. Không chạy build/test hay tự thử với tài khoản thật để hoàn tất bảng này.
