# Test trên UAT

## K-uat-testing-001 · Luồng mua membership trên booking site UAT
- Điều cần biết: Trang `/en/membership/choose-plan/<packageId>` cần id package ở cuối; thiếu id thì trang gọi `/Members/Website/undefined/MemberForm` và lỗi 404. Sau khi chọn loại khách, phần "Choose payment option" tải khoảng 8 giây (gọi `PriceMatrixPaymentType`), và nút CONTINUE chỉ mở khi đã chọn payment option. Form gồm 3 bước Choose plan, Details, Payment.
- Khi nào dùng: Viết script Playwright mua membership trên booking site UAT, nút Continue bị khóa.
- Bằng chứng: quan sát trên booking site UAT CADW ngày 2026-12-15, session 4807374b
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-16
