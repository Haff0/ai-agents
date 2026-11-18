import { Injectable, inject } from '@angular/core';
import type { ApiInput, ApiOperations } from '@hrm/api';
import { HRM_API_CLIENT } from './api.providers';

/** Gọi API có kiểu theo key operation sinh từ OpenAPI (plan 038). Không chép tay DTO. */
@Injectable({ providedIn: 'root' })
export class ApiService {
  private readonly client = inject(HRM_API_CLIENT);

  request<K extends keyof ApiOperations>(
    operation: K,
    input: ApiInput<K>,
    signal?: AbortSignal,
  ): Promise<ApiOperations[K]['response']> {
    return this.client.request(operation, input, signal);
  }
}
