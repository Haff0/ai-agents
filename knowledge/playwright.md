# Playwright

## K-playwright-001 · ng-select và mat-select không dùng được selectOption
- Điều cần biết: ng-select và mat-select của Angular là component tự vẽ, không phải thẻ `select` gốc, nên `locator.selectOption` của Playwright không dùng được. Phải click vào ô của control để mở danh sách rồi click option (`.ng-option` hoặc `mat-option`). Nên đọc HTML thật để biết control là loại nào trước khi viết selector.
- Khi nào dùng: Tự động điền form Angular bằng Playwright, `selectOption` báo lỗi phần tử không phải select, dropdown không chọn được.
- Bằng chứng: https://playwright.dev/docs/api/class-locator#locator-select-option (`selectOption` chỉ cho phần tử `select`)
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-18
