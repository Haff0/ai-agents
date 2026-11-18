import { DOCUMENT, InjectionToken, Provider, inject } from '@angular/core';
import { HrmApiClient } from '@hrm/api';
import { SessionService } from './session.service';

/**
 * Gốc URL của Hrm.Api. Mặc định cùng origin với dashboard (nginx chuyển tiếp `/api`, `ng serve` dùng proxy).
 * Có thể đặt `<meta name="hrm-api-base" content="https://api.example/">` trong index.html khi API ở origin khác
 * (khi đó phải thêm origin dashboard vào `Cors:AllowedOrigins` của API).
 */
export const API_BASE_URL = new InjectionToken<string>('API_BASE_URL', {
  providedIn: 'root',
  factory: () => {
    const doc = inject(DOCUMENT);
    const configured = doc.querySelector('meta[name="hrm-api-base"]')?.getAttribute('content')?.trim();
    return configured || doc.location.origin + '/';
  },
});

/** Cho phép test thay `fetch` thật. */
export const FETCH = new InjectionToken<typeof fetch>('FETCH', {
  providedIn: 'root',
  factory: () => globalThis.fetch.bind(globalThis),
});

export const HRM_API_CLIENT = new InjectionToken<HrmApiClient>('HRM_API_CLIENT');

/** Một điểm gắn credential duy nhất: client đọc key từ phiên trong bộ nhớ ở mỗi lần gọi. */
export function provideHrmApi(): Provider {
  return {
    provide: HRM_API_CLIENT,
    useFactory: () => {
      const session = inject(SessionService);
      return new HrmApiClient(inject(API_BASE_URL), () => session.apiKey(), inject(FETCH));
    },
  };
}
