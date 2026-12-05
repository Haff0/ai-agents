# Ý tưởng phát triển

Danh sách 10 ý tưởng phát triển cho AI workspace này, mỗi ý một file riêng. Đây là **ý tưởng**, chưa phải plan: chưa có phạm vi chốt, chưa có người nhận. Khi chọn làm một ý, chuyển nó thành plan bằng skill `plan-author` (xem [Plans](../plans/README.md)).

Các ý tưởng được viết dựa trên cấu trúc hiện có của workspace (skills, agents, routines, lessons, worktree) và chưa kiểm chứng với code của các repo trong `src/`. Chỗ nào là giả định đều ghi rõ trong mục "Giả định cần kiểm chứng" của file đó.

## Bảng tổng hợp

| # | Ý tưởng | Hướng | Giá trị | Công sức | Rủi ro |
| --- | --- | --- | --- | --- | --- |
| 01 | [Jira-to-PR pipeline](01-jira-to-pr-pipeline.md) | Tự động hóa quy trình | Rất cao | Cao | Trung bình |
| 02 | [Release notes tự động](02-release-notes-tu-dong.md) | Tự động hóa quy trình | Trung bình | Thấp | Thấp |
| 03 | [Test-gap hunter](03-test-gap-hunter.md) | Chất lượng | Cao | Trung bình | Trung bình |
| 04 | [Guard chống commit nhầm](04-guard-chong-commit-nham.md) | An toàn | Cao | Thấp | Thấp |
| 05 | [Multi-model review](05-multi-model-review.md) | Chất lượng | Cao | Trung bình | Thấp |
| 06 | [Lessons đo được](06-lessons-do-duoc.md) | Học hỏi | Trung bình | Thấp | Thấp |
| 07 | [Bản đồ kiến trúc tự cập nhật](07-ban-do-kien-truc-tu-cap-nhat.md) | Tri thức | Cao | Trung bình | Trung bình |
| 08 | [Router chọn model theo độ phức tạp](08-router-chon-model.md) | Chi phí | Cao | Cao | Trung bình |
| 09 | [Đóng gói ai-kit thành template](09-dong-goi-ai-kit-template.md) | Mở rộng framework | Trung bình | Trung bình | Thấp |
| 10 | [Onboarding bằng tutor](10-onboarding-bang-tutor.md) | Con người | Trung bình | Trung bình | Thấp |

## Thứ tự đề xuất

1. **04** trước: rẻ, thấy lợi ngay, chặn được lỗi nghiêm trọng (đẩy nhầm file cấu hình).
2. **06** và **02**: rẻ, dùng lại routine có sẵn, cho kết quả nhìn thấy được.
3. **01** khi 04 đã chạy: pipeline tự động cần lớp bảo vệ của 04 trước.
4. **05**, **03**, **07**: nâng chất lượng khi pipeline đã có.
5. **08**, **09**, **10**: tối ưu và mở rộng sau cùng.

## Phụ thuộc giữa các ý tưởng

- 01 cần 04 (bảo vệ) và hưởng lợi từ 03, 05 (chất lượng).
- 08 cung cấp lớp chọn model cho 01, 03, 05.
- 06 cung cấp dữ liệu cho 04 (quy tắc nào hay bị vi phạm thì đưa vào guard).
- 07 cung cấp nội dung cho 10.
- 09 độc lập, nhưng nên làm sau khi 04 và 01 ổn định để template có sẵn các phần đó.
