# HRM AI Dashboard (plan 009)

SPA Angular 21 (standalone, signals, zoneless, TypeScript strict, Angular Material) để theo dõi và điều phối WorkRequest. Chỉ gọi API `Hrm.Api`, không truy cập DB.

## Chạy khi phát triển

```bash
npm ci
npm start          # ng serve trên http://localhost:4200, proxy /api và /health tới http://localhost:5245
```

API (`dotnet run --project src/Hrm.Api`) cần chạy ở cổng 5245 (`launchSettings.json`). Đăng nhập bằng một API key của `Auth:ApiKeys`; key chỉ nằm trong bộ nhớ của tab (tải lại trang phải nhập lại).

## Kiểm tra

```bash
npm run lint       # angular-eslint (gồm a11y template) + chặn [innerHTML]/bypassSecurityTrust*
npm run test:ci    # Vitest
npm run build      # bản production vào dist/hrm-dashboard/browser
npm run e2e        # Playwright (cần `npx playwright install chromium` một lần và `npm run build` trước)
```

## Chạy bằng Docker

`docker compose up -d --build hrm-web` (build context là gốc repo vì dashboard import `clients/typescript/api.ts`). Mở `http://localhost:${HRM_WEB_HTTP_PORT:-8088}`; nginx chuyển tiếp `/api` tới `hrm-api:8080` cùng origin và đặt CSP có nonce (`deploy/security-headers.conf`). Chi tiết vận hành: `documentation/getting-started/06-operations.md`.

## Trang

| Route | Nội dung |
|-------|----------|
| `/requests`, `/requests/:id` | Danh sách (lọc, cursor), chi tiết realtime (SSE), huỷ/retry, transcript, patch, DAG dispatch |
| `/approvals` | Cổng duyệt plan/diff và request vượt ngân sách |
| `/cost` | Chi phí theo model/plan/ngày/cli/tier/project, biểu đồ và bảng |

## Quy ước

- Client và DTO lấy từ `../clients/typescript/api.ts` (sinh từ OpenAPI bởi `scripts/api-contract.py`, plan 038) qua alias `@hrm/api`. Không chép tay DTO; đổi API thì sinh lại client.
- Mọi nội dung do AI sinh (summary, log, patch) hiển thị bằng interpolation `{{ }}`. Cấm `[innerHTML]`, `bypassSecurityTrust*`, `insertAdjacentHTML`.
- API ở origin khác: đặt `<meta name="hrm-api-base" content="https://api.example/">` trong `src/index.html` và thêm origin dashboard vào `Cors:AllowedOrigins` của API.
