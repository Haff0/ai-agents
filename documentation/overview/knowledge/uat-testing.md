# Test trên UAT

## K-uat-testing-001 · Luồng mua membership trên booking site UAT
- Điều cần biết: Trang `/en/membership/choose-plan/<packageId>` cần id package ở cuối; thiếu id thì trang gọi `/Members/Website/undefined/MemberForm` và lỗi 404. Sau khi chọn loại khách, phần "Choose payment option" tải khoảng 8 giây (gọi `PriceMatrixPaymentType`), và nút CONTINUE chỉ mở khi đã chọn payment option. Form gồm 3 bước Choose plan, Details, Payment.
- Khi nào dùng: Viết script Playwright mua membership trên booking site UAT, nút Continue bị khóa.
- Bằng chứng: quan sát trên booking site UAT CADW ngày 2026-12-15, session 4807374b
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-16

## K-uat-testing-002 · Form Details khi mua membership trên booking site UAT
- Điều cần biết: Ô văn bản dùng `formcontrolname` (`firstName`, `lastName`, `email`, `dateOfBirth`, `houseNameOrNumber` bắt buộc, `addressLine1`, `city`, `postalCode`), mỗi thành viên một bộ theo chỉ số (người thứ hai là `[1]`). Title và Country là ng-select (`formcontrolname` `salutations`, `country`), không phải mat-select; Country bắt buộc, giá trị hiện sẵn chỉ là placeholder nên phải mở danh sách và chọn thật; `confirmEmail` đã điền sẵn và bị khóa; ô đồng ý điều khoản là `mat-checkbox` cuối cùng. Ở bước Choose plan phải click vào `mat-radio-button`, click vào chữ không chọn được radio.
- Khi nào dùng: Viết script Playwright điền form Details khi mua membership trên UAT, nút CONTINUE TO PAYMENT bị khóa.
- Bằng chứng: HTML trang Details lưu từ booking site UAT CADW ngày 2026-12-15 (`.ai-run/web-capture/html/cadw-details.html`, không nằm trong Git), `tests/uat-web/uat_web/pages/membership.py:88`, session ddd11d14, 995c0e03
- Độ tin cậy: đã xác minh
- Số lần gặp: 2 · Kiểm tra lần cuối: 2026-12-25

## K-uat-testing-003 · capture.mjs cần --url cả ở chế độ steps
- Điều cần biết: `capture.mjs` bắt buộc có `--url` ở mọi chế độ, kể cả `--mode steps`; thiếu thì dừng ngay lúc khởi động.
- Khi nào dùng: Chạy kịch bản steps trên UAT bằng `capture.mjs`.
- Bằng chứng: `ai/tools/web-capture/capture.mjs:34`; session c86545b8
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-23

## K-uat-testing-004 · Bộ test web UAT bằng pytest-playwright
- Điều cần biết: Bộ test web UAT (Python + pytest-playwright) nằm ở `tests/uat-web` (page object trong `uat_web/pages/`, test trong `tests/`). Test tạo dữ liệu mang marker `writes_data` và chỉ chạy khi có `--allow-submit`. Thư mục `tests/` không được repo gốc theo dõi.
- Khi nào dùng: Viết hoặc chạy test tự động, smoke test web UAT.
- Bằng chứng: `tests/uat-web/README.md:23`, `tests/uat-web/README.md:43`, `tests/uat-web/README.md:129`; session 995c0e03
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-25
