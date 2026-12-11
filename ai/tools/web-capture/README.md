# web-capture: lấy API lỗi bằng Playwright + Edge

Chạy Microsoft Edge đã cài trên máy (`channel: msedge`, không tải trình duyệt riêng) qua `playwright-core`, ghi lại mọi request `xhr`/`fetch` trả về `>= 400` hoặc lỗi mạng, kèm request, response body và lỗi console.

## Cài một lần

```powershell
npm install --prefix ai/tools/web-capture
```

## Ba chế độ

| Chế độ | Ai thao tác | Dùng khi |
|---|---|---|
| `--mode login` | Người dùng | Đăng nhập một lần; phiên lưu ở profile, đóng cửa sổ là xong |
| `--mode manual` (mặc định) | Người dùng | Người dùng tự tái hiện lỗi, đóng cửa sổ để kết thúc (tối đa `--timeout-min`, mặc định 15) |
| `--mode steps --steps <file.mjs>` | AI | AI viết file bước, chạy tự động, thêm `--headless` để chạy ẩn |

```powershell
node ai/tools/web-capture/capture.mjs --url <portal-url> --mode login --profile cadw-partner
node ai/tools/web-capture/capture.mjs --url <portal-url> --mode steps --steps <scratchpad>/steps.mjs --profile cadw-partner --headless
```

File bước (để trong scratchpad, không để trong repo):

```js
export default async ({ page, context, log }) => {
  log('open New Booking');
  await page.getByText('New Booking').click();
  await page.getByText('Select event').click();
};
```

## Tham số khác

- `--profile <name>`: mỗi site/tài khoản một profile (mặc định `default`), ở `.ai-run/web-capture/profiles/<name>`.
- `--match <regex>`: chỉ ghi URL khớp (ví dụ `AvailableTickets`).
- `--all`: ghi cả request thành công.
- `--out <dir>`: thư mục kết quả (mặc định `.ai-run/web-capture/runs/<thời-gian>`).
- `--settle-ms <n>`: chờ request còn dở sau khi chạy xong các bước (mặc định 3000).

## Kết quả

- `calls.jsonl`: mỗi dòng một request (method, url, status, header, body; body tối đa 20.000 ký tự).
- `console.jsonl`: lỗi console và lỗi JS của trang.
- `final.png` (chỉ chế độ `steps`), `summary.json`. Lỗi in ra stdout dạng `[FAIL] <status> <method> <url>`.

## An toàn

- Header `Authorization`, `Cookie`, `Set-Cookie`, `X-Api-Key`, `X-XSRF-Token`, `X-CSRF-Token` bị thay bằng `[redacted]`.
- Profile chứa cookie đăng nhập: nằm trong `.ai-run/` (gitignored), không copy ra ngoài. AI không nhập mật khẩu; người dùng đăng nhập bằng `--mode login`.
- Request body có thể chứa dữ liệu khách hàng: chỉ dùng với UAT.
