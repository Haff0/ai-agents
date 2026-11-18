import { Injectable, computed, signal } from '@angular/core';
import type { Hrm_Application_Features_Projects_ProjectDto as ProjectDto } from '@hrm/api';

/**
 * Phiên đăng nhập chỉ nằm trong bộ nhớ: không ghi localStorage/sessionStorage/cookie.
 * Tải lại trang làm mất key, đây là chủ ý (plan 009, rủi ro "lộ API key ở trình duyệt").
 */
@Injectable({ providedIn: 'root' })
export class SessionService {
  private readonly key = signal<string | null>(null);

  readonly projects = signal<readonly ProjectDto[]>([]);
  readonly signedIn = computed(() => this.key() !== null);

  apiKey(): string | null {
    return this.key();
  }

  signIn(apiKey: string): void {
    const trimmed = apiKey.trim();
    if (!trimmed) throw new Error('API key must not be empty.');
    this.key.set(trimmed);
  }

  signOut(): void {
    this.key.set(null);
    this.projects.set([]);
  }
}
