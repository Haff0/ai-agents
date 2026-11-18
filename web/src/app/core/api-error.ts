import { HrmApiError } from '@hrm/api';

/** Chuỗi hiển thị cho lỗi API. Message của `HrmApiError` đã bỏ ký tự điều khiển và redact key. */
export function describeError(error: unknown): string {
  if (error instanceof HrmApiError) {
    const trace = error.traceId ? `, trace ${error.traceId}` : '';
    return `${error.message} (HTTP ${error.status}, ${error.errorCode}${trace})`;
  }
  if (error instanceof Error && error.name === 'AbortError') return 'Đã huỷ yêu cầu.';
  return 'Không gọi được API. Kiểm tra mạng hoặc địa chỉ API.';
}

export function isStatus(error: unknown, ...statuses: number[]): boolean {
  return error instanceof HrmApiError && statuses.includes(error.status);
}
