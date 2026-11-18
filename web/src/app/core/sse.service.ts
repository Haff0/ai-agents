import { Injectable, InjectionToken, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { ApiService } from './api.service';
import { isStatus } from './api-error';
import { SseEvent, SseParser } from './sse-parser';

/** Thời gian chờ trước lần nối lại thứ `attempt` (1, 2, ...). Test thay bằng 0. */
export const SSE_RETRY_DELAY = new InjectionToken<(attempt: number) => number>('SSE_RETRY_DELAY', {
  providedIn: 'root',
  factory: () => (attempt: number) => Math.min(30_000, 1_000 * 2 ** (attempt - 1)),
});

/**
 * Theo dõi `GET /api/v1/work-requests/{id}/events`. Đọc bằng fetch qua `HrmApiClient` (gửi được header `X-Api-Key`;
 * `EventSource` thì không). Server đóng stream khi request kết thúc → `complete`. Rớt mạng/5xx → nối lại có backoff.
 * 401/403/404 → `error` (không thử lại vô ích).
 */
@Injectable({ providedIn: 'root' })
export class SseService {
  private readonly api = inject(ApiService);
  private readonly retryDelay = inject(SSE_RETRY_DELAY);

  stream(id: string): Observable<SseEvent> {
    return new Observable<SseEvent>((subscriber) => {
      const abort = new AbortController();
      const run = async () => {
        let attempt = 0;
        while (!abort.signal.aborted) {
          try {
            const body = await this.api.request('GET /api/v1/work-requests/{id}/events', { path: { id } }, abort.signal);
            if (!body) break;
            const reader = body.getReader();
            const decoder = new TextDecoder();
            const parser = new SseParser();
            for (;;) {
              const { done, value } = await reader.read();
              if (done) break;
              const events = parser.push(decoder.decode(value, { stream: true }));
              if (events.length > 0) attempt = 0;
              events.forEach((e) => subscriber.next(e));
            }
            break; // server đóng stream bình thường
          } catch (error) {
            if (abort.signal.aborted) return;
            if (isStatus(error, 400, 401, 403, 404)) {
              subscriber.error(error);
              return;
            }
            attempt++;
            await sleep(this.retryDelay(attempt), abort.signal);
          }
        }
        if (!abort.signal.aborted) subscriber.complete();
      };
      void run();
      return () => abort.abort();
    });
  }
}

function sleep(ms: number, signal: AbortSignal): Promise<void> {
  return new Promise((resolve) => {
    const timer = setTimeout(resolve, ms);
    signal.addEventListener('abort', () => {
      clearTimeout(timer);
      resolve();
    }, { once: true });
  });
}
