# Knowledge changelog

Nhật ký do routine `daily-knowledge-distill` ghi sau mỗi lượt (mới nhất ở trên): thẻ mới, thẻ sửa, thẻ gỡ và mục bị loại ở cả hai tầng kiến thức. Đây là chỗ người dùng review; muốn đổi cách hệ thống học thì sửa `ai-project/routines/daily-knowledge-distill/SKILL.md` hoặc skill `knowledge-capture`. Thiết kế: [plan 084](../ai-plans/084-knowledge-tiers.md).

## 2026-12-14 (lượt 2)

- Thẻ mới (tầng tổng quát): `K-search-001` (`knowledge/search.md`) ripgrep bỏ qua thư mục bị `.gitignore`, nên repo con bị ignore cần search trực tiếp; `K-claude-code-003` (`knowledge/claude-code.md`) điều kiện chạy của scheduled task cục bộ trong app desktop (suy luận, lấy từ kết quả tool, chưa đối chiếu doc).
- Thẻ mới (tầng dự án Membership, `documentation/membership/knowledge/`): `K-plan-change-001` (chỉ lead gửi được yêu cầu đổi gói), `K-plan-change-002` (downgrade chỉ đặt lịch đến kỳ gia hạn, cần `PriceMatrixUpgradeMap` đang hiệu lực), `K-joint-membership-001` (chưa có chức năng đổi lead; charge, thẻ, plan change gắn với Id của lead).
- Thẻ mới (tầng dự án overview, `documentation/overview/knowledge/`): `K-payments-001` (cổng thanh toán theo repo: GlobalPay và ePDQ ở Stock, Opayo ở Ticketing, Shopify chỉ đồng bộ dữ liệu).
- Tất cả thẻ dự án đã đối chiếu với code hiện tại. Thẻ sửa: không. Thẻ gỡ: không. Thẻ cũ lỗi thời (`--check`): không.
- Mục bị loại: không. Không ghi fact: nội dung ticket và trạng thái task (một lần), thay đổi `.gitignore` của repo gốc (đọc thẳng từ file).
- Session đã đọc: 4 (eab3748e, 3dcdb888, 61a41310, 2b7442a5); bỏ qua 1 session của routine.

## 2026-12-14

- Thẻ mới (tầng tổng quát): `K-git-001` (`knowledge/git.md`) stash dùng chung giữa worktree; `K-git-002` (`knowledge/git.md`) `worktree remove` và `branch -d` có kiểm tra an toàn; `K-stripe-001` (`knowledge/stripe.md`) webhook chỉ nhận sự kiện đã đăng ký; `K-stripe-002` (`knowledge/stripe.md`) `charge.refunded` cho hoàn một phần lẫn toàn phần; `K-sql-server-001` (`knowledge/sql-server.md`) unique index lỗi khi đã có dữ liệu trùng; `K-claude-code-002` (`knowledge/claude-code.md`) hook PostToolUse có thể format lại file sau Edit. Bốn thẻ Stripe và SQL là suy luận hoặc tổng quát; hai thẻ git và thẻ claude-code đã đối chiếu.
- Thẻ sửa: không. Thẻ gỡ: không.
- Thẻ mới (tầng dự án Membership, `documentation/membership/knowledge/`): `K-price-matrix-001` (chọn bảng giá theo tập con attribute), `K-refund-001` (chưa có luồng hoàn tiền trong app), `K-refund-002` (đường dẫn webhook charge có thể không khớp controller; cần xác minh lại), `K-gift-aid-001` (unique index GiftAidAllocations chỉ có ở nhánh YC-968), `K-testing-001` (solution không có project test).
- `.gitignore` đã cho phép theo dõi `documentation/*/knowledge/**` (commit `2c87fa8`), nên thư mục knowledge của mọi repo được publish.
- Mục bị loại: không. Bài học về quy trình (gateway, prompt quá dài, ghi đè commit) thuộc `LESSONS`, không ghi ở đây.
- Session đã đọc: 2 (b069d779, 05b00787).

## 2026-12-13

- Thẻ mới: `K-claude-code-001` (`knowledge/claude-code.md`), từ inbox KI-20261213-002: input JSON của hook Stop và cấu trúc transcript JSONL; đối chiếu doc chính thức và script digest đang chạy được.
- Thẻ sửa: không. Thẻ gỡ: không. Mục inbox bị loại: không.
- Session đã đọc: 1 (2acb3edd). Không ghi fact: các việc trong thread làm trên repo khác ngoài workspace, không xác minh được ở đây (giới hạn context nạp sẵn, gateway từ chối `git init`).
