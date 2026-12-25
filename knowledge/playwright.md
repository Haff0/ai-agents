# Playwright

## K-playwright-001 · ng-select và mat-select không dùng được selectOption
- Điều cần biết: ng-select và mat-select của Angular là component tự vẽ, không phải thẻ `select` gốc, nên `locator.selectOption` của Playwright không dùng được. Phải click vào ô của control để mở danh sách rồi click option (`.ng-option` hoặc `mat-option`). Nên đọc HTML thật để biết control là loại nào trước khi viết selector.
- Khi nào dùng: Tự động điền form Angular bằng Playwright, `selectOption` báo lỗi phần tử không phải select, dropdown không chọn được.
- Bằng chứng: https://playwright.dev/docs/api/class-locator#locator-select-option (`selectOption` chỉ cho phần tử `select`)
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-18

## K-playwright-002 · Lưu trang đã render để xem offline bằng MHTML
- Điều cần biết: `page.content()` chỉ trả DOM, nên mở offline sẽ mất CSS và ảnh. Muốn một file xem lại đúng giao diện thì mở CDP session (chỉ Chromium) và gọi `Page.captureSnapshot` với `format: mhtml`.
- Khi nào dùng: Lưu trang web đã render để xem offline, HTML lưu ra mất giao diện.
- Bằng chứng: https://chromedevtools.github.io/devtools-protocol/tot/Page/#method-captureSnapshot ; thử trên example.com ra file multipart
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-23
