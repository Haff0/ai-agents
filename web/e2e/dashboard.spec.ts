import { expect, test } from '@playwright/test';
import { GOOD_KEY, MockApi, XSS, a11yViolations, sse, watchPage } from './mock-api';

const project = { id: 'p1', name: 'Alpha' };
const request = (status: string, extra: object = {}) => ({
  id: 'w1',
  title: 'Thêm tính năng',
  status,
  summary: XSS,
  updatedUtc: '2026-10-23T08:00:00Z',
  projectId: 'p1',
  ...extra,
});
const runs = [
  { id: 'r1', cli: 'claude', model: 'opus', tier: 'T3', status: 'Running', startedUtc: '2026-10-23T08:00:00Z', errorMessage: XSS },
];

test('login, list, realtime detail, cancel — AI text stays text and CSP is clean', async ({ page }) => {
  const csp = await watchPage(page);
  const api = new MockApi(page);
  let detailStatus = 'Running';
  let detailSummary = XSS;
  let cancelled = false;
  api
    .json('GET', '/api/v1/projects', { items: [project], nextCursor: null })
    .json('GET', '/api/v1/work-requests', { items: [request('Running')], nextCursor: null })
    .on('GET', '/api/v1/work-requests/w1', (route) =>
      route.fulfill({ contentType: 'application/json', body: JSON.stringify({ ...request(detailStatus), summary: detailSummary, runs }) }),
    )
    .on('GET', '/api/v1/work-requests/w1/events', async (route) => {
      // Server gửi trạng thái mới rồi đóng stream khi request kết thúc.
      // Như API thật: GET chi tiết sau đó trả đúng trạng thái/summary mới nhất.
      detailStatus = cancelled ? 'Cancelled' : 'AwaitingApproval';
      detailSummary = cancelled ? 'Đã huỷ' : 'Chờ duyệt plan';
      await route.fulfill({
        status: 200,
        headers: { 'Content-Type': 'text/event-stream', 'Cache-Control': 'no-cache' },
        body: cancelled
          ? sse(['status', { id: 'w1', status: 'Cancelled', summary: 'Đã huỷ' }])
          : sse(['status', { id: 'w1', status: 'Running', summary: XSS }], ['status', { id: 'w1', status: 'AwaitingApproval', summary: 'Chờ duyệt plan' }]),
      });
    })
    .on('POST', '/api/v1/work-requests/w1/cancel', (route) => {
      cancelled = true;
      detailStatus = 'Cancelling';
      return route.fulfill({ status: 202, contentType: 'application/json', body: JSON.stringify({ id: 'w1' }) });
    });
  await api.install();

  // 1. Chưa đăng nhập → bị chuyển tới /login; key sai → báo lỗi, không vào được.
  await page.goto('/requests');
  await expect(page).toHaveURL(/\/login\?returnUrl=%2Frequests$/);
  await page.getByLabel('API key').fill('wrong-key');
  await page.getByRole('button', { name: 'Đăng nhập' }).click();
  await expect(page.getByRole('alert')).toContainText('Unauthorized (HTTP 401, auth.unauthorized');
  await expect(page).toHaveURL(/\/login/);

  // 2. Key đúng → danh sách.
  await page.getByLabel('API key').fill(GOOD_KEY);
  await page.getByRole('button', { name: 'Đăng nhập' }).click();
  await expect(page).toHaveURL(/\/requests$/);
  await expect(page.getByRole('link', { name: 'Thêm tính năng' })).toBeVisible();
  await expect(page.locator('.summary').first()).toHaveText(XSS);
  expect(await a11yViolations(page)).toEqual([]);

  // 3. Chi tiết: trạng thái đổi qua SSE mà không tải lại trang.
  await page.evaluate(() => ((window as unknown as { __marker: number }).__marker = 42));
  await page.getByRole('link', { name: 'Thêm tính năng' }).click();
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('Thêm tính năng');
  await expect(page.locator('header hrm-status-badge')).toHaveText('AwaitingApproval');
  await expect(page.locator('section .text-block').first()).toHaveText('Chờ duyệt plan');
  expect(await page.evaluate(() => (window as unknown as { __marker?: number }).__marker)).toBe(42);
  await expect(page.locator('.run .text-block')).toHaveText(XSS);
  expect(await a11yViolations(page)).toEqual([]);

  // 4. Huỷ.
  await page.getByRole('button', { name: 'Huỷ' }).click();
  await expect(page.getByRole('status')).toContainText('Đã gửi yêu cầu huỷ');
  expect(api.requests.some((r) => r.method === 'POST' && r.path === '/api/v1/work-requests/w1/cancel')).toBe(true);

  // Không phần tử nào do nội dung AI tạo ra, không script nào chạy, CSP không bị vi phạm, key không nằm trong URL.
  expect(await page.evaluate(() => (window as unknown as { __xss?: number }).__xss)).toBeUndefined();
  expect(await page.locator('main script, main img').count()).toBe(0);
  expect(csp.violations).toEqual([]);
  expect(api.requests.filter((r) => r.apiKey === GOOD_KEY).length).toBeGreaterThan(3);
  expect(page.url()).not.toContain(GOOD_KEY);
});

test('reloading the page forgets the key (memory-only session)', async ({ page }) => {
  const api = new MockApi(page).json('GET', '/api/v1/projects', { items: [project], nextCursor: null }).json('GET', '/api/v1/work-requests', { items: [], nextCursor: null });
  await api.install();
  await page.goto('/login');
  await page.getByLabel('API key').fill(GOOD_KEY);
  await page.getByRole('button', { name: 'Đăng nhập' }).click();
  await expect(page).toHaveURL(/\/requests$/);
  expect(await page.evaluate(() => JSON.stringify({ ...localStorage }) + JSON.stringify({ ...sessionStorage }))).not.toContain(GOOD_KEY);
  await page.reload();
  await expect(page).toHaveURL(/\/login/);
});

test('follows the system colour scheme and lets the user override it', async ({ page }, testInfo) => {
  const api = new MockApi(page);
  await api.install();
  await page.goto('/login');
  await expect(page.getByRole('heading', { name: 'Đăng nhập dashboard' })).toBeVisible();
  const luminance = () =>
    page.evaluate(() => {
      const [r, g, b] = getComputedStyle(document.body).backgroundColor.match(/\d+(\.\d+)?/g)!.map(Number);
      return (0.2126 * r + 0.7152 * g + 0.0722 * b) / 255;
    });
  const dark = testInfo.project.use.colorScheme === 'dark';
  if (dark) expect(await luminance()).toBeLessThan(0.3);
  else expect(await luminance()).toBeGreaterThan(0.7);

  // Vòng chuyển: theo hệ thống -> sáng -> tối; chế độ tối ép nền tối kể cả khi hệ thống sáng.
  await page.getByRole('button', { name: /Giao diện/ }).click(); // sáng
  expect(await luminance()).toBeGreaterThan(0.7);
  await page.getByRole('button', { name: /Giao diện/ }).click(); // tối
  expect(await luminance()).toBeLessThan(0.3);
  expect(await a11yViolations(page)).toEqual([]);
});

test('serves security headers with a per-request CSP nonce', async ({ request }) => {
  const a = await request.get('/requests');
  const b = await request.get('/requests');
  const policy = a.headers()['content-security-policy'];
  expect(policy).toContain("script-src 'self'");
  expect(policy).toContain("frame-ancestors 'none'");
  expect(policy).not.toContain('unsafe-inline');
  expect(policy).not.toBe(b.headers()['content-security-policy']);
  expect(a.headers()['x-content-type-options']).toBe('nosniff');
  const nonce = /'nonce-([^']+)'/.exec(policy)![1];
  // Bản build viết thuộc tính thành chữ thường; thuộc tính HTML không phân biệt hoa thường.
  expect((await a.text()).toLowerCase()).toContain(`ngcspnonce="${nonce.toLowerCase()}"`);
});

test('cost page shows totals matching the report and draws the chart', async ({ page }) => {
  const csp = await watchPage(page);
  const costs: URL[] = [];
  const api = new MockApi(page)
    .json('GET', '/api/v1/projects', { items: [project], nextCursor: null })
    .json('GET', '/api/v1/work-requests', { items: [], nextCursor: null })
    .on('GET', '/api/v1/reports/cost', (route, url) => {
      costs.push(url);
      return route.fulfill({
        contentType: 'application/json',
        body: JSON.stringify({
          groupBy: url.searchParams.get('groupBy'),
          totalCostUsd: 1.5,
          runs: 5,
          pricedRuns: 5,
          inputTokens: 1000,
          outputTokens: 500,
          truncated: false,
          groups: [
            { key: 'opus', costUsd: 1.0, runs: 3, pricedRuns: 3, inputTokens: 600, outputTokens: 300 },
            { key: 'sonnet', costUsd: 0.5, runs: 2, pricedRuns: 2, inputTokens: 400, outputTokens: 200 },
          ],
        }),
      });
    });
  await api.install();

  await page.goto('/login?returnUrl=%2Fcost');
  await page.getByLabel('API key').fill(GOOD_KEY);
  await page.getByRole('button', { name: 'Đăng nhập' }).click();
  await expect(page).toHaveURL(/\/cost$/);
  await expect(page.locator('.total')).toContainText('1.50 USD');
  await expect(page.locator('tbody tr')).toHaveCount(2);
  await expect(page.locator('tbody tr').first()).toContainText('opus');
  await expect(page.locator('canvas')).toHaveAttribute('aria-label', /opus 1\.00 USD/);
  // Chart.js đã vẽ: canvas có kích thước và ít nhất một pixel không trong suốt.
  const drawn = await page.locator('canvas').evaluate((c: HTMLCanvasElement) => {
    const data = c.getContext('2d')!.getImageData(0, 0, c.width, c.height).data;
    return c.width > 0 && data.some((v, i) => i % 4 === 3 && v > 0);
  });
  expect(drawn).toBe(true);
  expect(costs[0].searchParams.get('groupBy')).toBe('model');
  expect(await a11yViolations(page)).toEqual([]);
  expect(csp.violations).toEqual([]);
});

test('approval queue approves a plan and the dispatch DAG shows the blocked package', async ({ page }) => {
  const csp = await watchPage(page);
  const hash = 'b'.repeat(64);
  let decided = false;
  const api = new MockApi(page)
    .json('GET', '/api/v1/projects', { items: [project], nextCursor: null })
    .on('GET', '/api/v1/work-requests', (route, url) => {
      const status = url.searchParams.get('status');
      const items =
        status === 'AwaitingApproval' && !decided
          ? [request('AwaitingApproval', { id: 'w9', title: 'Cần duyệt plan' })]
          : status === 'Failed'
            ? [request('Failed', { id: 'w8', title: 'Vượt ngân sách', summary: 'BudgetExceeded: cap' })]
            : status
              ? []
              : [request('Failed', { id: 'd1', title: 'Dispatch 009' })];
      return route.fulfill({ contentType: 'application/json', body: JSON.stringify({ items, nextCursor: null }) });
    })
    .json('GET', '/api/v1/work-requests/w9/approval', {
      id: 'a9',
      workRequestId: 'w9',
      stage: 'Plan',
      decision: 'Pending',
      reasons: 'protected path',
      snapshot: 'Plan: ' + XSS,
      snapshotHash: hash,
      expiresUtc: '2026-10-24T08:00:00Z',
    })
    .on('POST', '/api/v1/work-requests/w9/approve', async (route) => {
      expect(route.request().postDataJSON()).toEqual({ expectedHash: hash, reason: null });
      decided = true;
      await route.fulfill({ contentType: 'application/json', body: JSON.stringify({ id: 'a9', decision: 'Approved' }) });
    })
    .json('GET', '/api/v1/work-requests/d1', {
      ...request('Failed', { id: 'd1', title: 'Dispatch 009', summary: 'Dispatch incomplete' }),
      runs: [],
    })
    .json('GET', '/api/v1/work-requests/d1/dispatch-report', {
      workRequestId: 'd1',
      planId: '009',
      status: 'Incomplete',
      green: false,
      maxParallel: 2,
      peakParallel: 2,
      buildPassed: null,
      levels: [['A'], ['B'], ['C']],
      packages: [
        { id: 'A', title: 'Schema', status: 'Accepted', dependsOn: [], runs: 1, escalations: 0, merge: 'merged', findings: 0 },
        { id: 'B', title: 'API', status: 'Accepted', dependsOn: ['A'], runs: 1, escalations: 0, merge: 'merged', findings: 0 },
        { id: 'C', title: 'UI', status: 'Blocked', dependsOn: ['A', 'B'], runs: 1, escalations: 0, merge: 'not-merged', findings: 1, reason: XSS },
      ],
    });
  await api.install();

  await page.goto('/login?returnUrl=%2Fapprovals');
  await page.getByLabel('API key').fill(GOOD_KEY);
  await page.getByRole('button', { name: 'Đăng nhập' }).click();
  await expect(page).toHaveURL(/\/approvals$/);
  await expect(page.getByRole('link', { name: 'Cần duyệt plan' })).toBeVisible();
  await expect(page.getByRole('link', { name: 'Vượt ngân sách' })).toBeVisible();
  await page.getByText('Xem nội dung cần duyệt').click();
  await expect(page.locator('.snapshot')).toHaveText('Plan: ' + XSS);
  expect(await a11yViolations(page)).toEqual([]);
  await page.getByRole('button', { name: 'Duyệt', exact: true }).click();
  await expect(page.getByRole('status')).toContainText('Đã duyệt');
  await expect(page.getByRole('link', { name: 'Cần duyệt plan' })).toHaveCount(0);

  await page.getByRole('link', { name: 'Yêu cầu', exact: true }).click();
  await page.getByRole('link', { name: 'Dispatch 009' }).click();
  await expect(page.getByRole('heading', { name: 'DAG dispatch' })).toBeVisible();
  await expect(page.locator('hrm-dispatch-dag .blocked')).toHaveText('Package bị chặn: C');
  await expect(page.locator('hrm-dispatch-dag svg .node')).toHaveCount(3);
  await expect(page.locator('hrm-dispatch-dag svg .edge')).toHaveCount(3);
  await expect(page.locator('hrm-dispatch-dag .reason')).toHaveText(XSS);
  expect(await a11yViolations(page)).toEqual([]);
  expect(await page.evaluate(() => (window as unknown as { __xss?: number }).__xss)).toBeUndefined();
  expect(csp.violations).toEqual([]);
});
