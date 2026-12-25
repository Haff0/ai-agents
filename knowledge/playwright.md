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

## K-playwright-003 · Checkbox Angular Material: bấm khung bao thay vì input
- Điều cần biết: `mat-checkbox` có input native nằm trong `div.mdc-checkbox` và có thể bị che. Bấm vào khung bao `div.mdc-checkbox` hoặc label, rồi kiểm tra bằng `expect(checkbox).to_be_checked()`.
- Khi nào dùng: Playwright không tick được checkbox Angular Material hoặc checkbox tùy biến.
- Bằng chứng: https://material.angular.io/components/checkbox/overview ; test trên một form Angular pass sau khi đổi sang bấm khung bao
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-25

## K-playwright-004 · Profile trình duyệt đang mở thì không launch thêm được
- Điều cần biết: Một thư mục profile (user data dir) của Edge/Chrome chỉ dùng được cho một tiến trình trình duyệt tại một thời điểm. `launch_persistent_context` trên profile đang mở sẽ fail (đã gặp Edge thoát mã 21); đóng cửa sổ đang dùng profile rồi chạy lại.
- Khi nào dùng: `launch_persistent_context` lỗi, exit code 21, profile bị khóa.
- Bằng chứng: https://playwright.dev/docs/api/class-browsertype#browser-type-launch-persistent-context ; quan sát trên profile đang có nhiều tiến trình Edge
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-25
