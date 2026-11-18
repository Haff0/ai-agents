import AxeBuilder from '@axe-core/playwright';
import { Page, Route } from '@playwright/test';

export const GOOD_KEY = 'e2e-good-key';
export const XSS = '<script>window.__xss=1</script><img src=x onerror="window.__xss=2">';

type Handler = (route: Route, url: URL) => Promise<void> | void;

/** API giả lập ở tầng mạng của trình duyệt: kiểm tra header X-Api-Key như API thật. */
export class MockApi {
  readonly requests: { method: string; path: string; apiKey: string | null; projectId: string | null }[] = [];
  private readonly handlers: { method: string; path: string | RegExp; handler: Handler }[] = [];

  constructor(private readonly page: Page) {}

  on(method: string, path: string | RegExp, handler: Handler): this {
    this.handlers.unshift({ method, path, handler });
    return this;
  }

  json(method: string, path: string | RegExp, body: unknown, status = 200): this {
    return this.on(method, path, (route) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) }));
  }

  async install(): Promise<void> {
    await this.page.route('**/api/**', async (route) => {
      const request = route.request();
      const url = new URL(request.url());
      const apiKey = (await request.headerValue('x-api-key')) ?? null;
      this.requests.push({ method: request.method(), path: url.pathname, apiKey, projectId: await request.headerValue('x-project-id') });
      if (apiKey !== GOOD_KEY) {
        await route.fulfill({
          status: 401,
          contentType: 'application/problem+json',
          body: JSON.stringify({ status: 401, title: 'Unauthorized', errorCode: 'auth.unauthorized', traceId: 't-401' }),
        });
        return;
      }
      const match = this.handlers.find(
        (h) => h.method === request.method() && (typeof h.path === 'string' ? h.path === url.pathname : h.path.test(url.pathname)),
      );
      if (!match) {
        await route.fulfill({ status: 404, contentType: 'application/problem+json', body: JSON.stringify({ status: 404, title: 'Not Found', errorCode: 'test.not_mocked' }) });
        return;
      }
      await match.handler(route, url);
    });
  }
}

export function sse(...events: [name: string, data: unknown][]): string {
  return events.map(([name, data]) => `event: ${name}\ndata: ${JSON.stringify(data)}\n\n`).join(': heartbeat\n\n');
}

/** Ghi lại mọi vi phạm CSP và mọi lần trang tải lại (marker trên window mất). */
export async function watchPage(page: Page): Promise<{ violations: string[] }> {
  const state = { violations: [] as string[] };
  await page.exposeFunction('__reportCsp', (v: string) => state.violations.push(v));
  await page.addInitScript(() => {
    document.addEventListener('securitypolicyviolation', (e) =>
      (window as unknown as { __reportCsp(v: string): void }).__reportCsp(`${e.violatedDirective} ${e.blockedURI}`),
    );
  });
  return state;
}

/** Vi phạm WCAG 2 A/AA theo axe-core, kèm selector và mô tả để đọc được ngay khi test đỏ. */
export async function a11yViolations(page: Page): Promise<string[]> {
  const result = await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa']).analyze();
  return result.violations.flatMap((v) => v.nodes.map((n) => `${v.id} ${n.target.join(' ')}: ${n.failureSummary ?? ''}`));
}
