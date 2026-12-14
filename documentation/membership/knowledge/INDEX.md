# Knowledge index: kiến thức dự án Membership

<!-- generated-by: ai/tools/Get-KnowledgeCandidates.py --write-index; không sửa tay -->

Mỗi thẻ một dòng: chỉ mở file chủ đề của thẻ liên quan đến việc đang làm.

## [gift-aid](gift-aid.md)

- `K-gift-aid-001` Unique index GiftAidAllocations chỉ có ở nhánh YC-968: deploy migration Gift Aid, hoặc review PR #2300.

## [price-matrix](price-matrix.md)

- `K-price-matrix-001` Chọn bảng giá theo tập con attribute: sửa logic giá, hoặc điều tra vì sao một thành viên bị tính sai giá hay email nhắc không khớp số tiền charge.

## [refund](refund.md)

- `K-refund-001` Membership chưa có luồng hoàn tiền trong app: thiết kế hoàn tiền hoặc đảo phân bổ Gift Aid cho membership.
- `K-refund-002` Đường dẫn webhook charge có thể không khớp controller: trước khi deploy phần xử lý hoàn tiền qua webhook, hoặc khi sự kiện Stripe của membership không chạy. _(Cần xác minh lại)_

## [testing](testing.md)

- `K-testing-001` Solution Membership chưa có project test: task yêu cầu unit test cho Membership, hoặc đánh giá mức độ kiểm chứng của một thay đổi.
