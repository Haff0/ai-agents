import { Provider } from '@angular/core';
import { API_BASE_URL, FETCH, provideHrmApi } from '../app/core/api.providers';

export interface RecordedCall {
  readonly method: string;
  readonly url: URL;
  readonly headers: Headers;
  readonly body: unknown;
}

type Handler = (call: RecordedCall) => Response | Promise<Response>;

/** `fetch` giả: ghi lại từng lời gọi để kiểm header/query thật do `HrmApiClient` tạo ra. */
export class FakeApi {
  readonly calls: RecordedCall[] = [];
  private readonly routes: { method: string; path: string | RegExp; handler: Handler }[] = [];

  on(method: string, path: string | RegExp, handler: Handler): this {
    this.routes.unshift({ method, path, handler });
    return this;
  }

  readonly fetch: typeof fetch = async (input, init) => {
    const url = new URL(input instanceof Request ? input.url : String(input));
    const call: RecordedCall = {
      method: init?.method ?? 'GET',
      url,
      headers: new Headers(init?.headers),
      body: typeof init?.body === 'string' ? JSON.parse(init.body) : undefined,
    };
    this.calls.push(call);
    const route = this.routes.find(
      (r) => r.method === call.method && (typeof r.path === 'string' ? r.path === url.pathname : r.path.test(url.pathname)),
    );
    if (!route) return problem(404, 'test.not_routed', `No fake route for ${call.method} ${url.pathname}`);
    return route.handler(call);
  };

  providers(): Provider[] {
    return [provideHrmApi(), { provide: FETCH, useValue: this.fetch }, { provide: API_BASE_URL, useValue: 'http://api.test/' }];
  }
}

export function json(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
}

export function problem(status: number, errorCode: string, title: string): Response {
  return new Response(JSON.stringify({ status, title, errorCode, traceId: 'trace-1' }), {
    status,
    headers: { 'Content-Type': 'application/problem+json' },
  });
}

/** Chờ các microtask (promise của fetch giả) chạy xong. */
export async function settle(times = 5): Promise<void> {
  for (let i = 0; i < times; i++) await new Promise<void>((r) => setTimeout(r, 0));
}
