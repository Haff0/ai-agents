import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';

type Tone = 'queued' | 'running' | 'wait' | 'ok' | 'bad' | 'neutral';

const TONES: Readonly<Record<string, Tone>> = {
  Queued: 'queued',
  Pending: 'queued',
  Running: 'running',
  Cancelling: 'running',
  WaitingForProvider: 'wait',
  AwaitingApproval: 'wait',
  Blocked: 'wait',
  Completed: 'ok',
  Accepted: 'ok',
  Approved: 'ok',
  Failed: 'bad',
  Rejected: 'bad',
  Cancelled: 'bad',
  Expired: 'bad',
};

/** Nhãn trạng thái: màu theo nhóm, chữ luôn là văn bản (không phụ thuộc màu để hiểu nghĩa). */
@Component({
  selector: 'hrm-status-badge',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<span class="badge" [class]="'badge ' + tone()">{{ status() }}</span>`,
  styles: `
    .badge { display: inline-block; padding: 0.1rem 0.55rem; border-radius: 999px; font-size: 0.8rem;
      font-weight: 500; border: 1px solid currentColor; white-space: nowrap; }
    .queued { color: var(--hrm-tone-queued); }
    .running { color: var(--hrm-tone-running); }
    .wait { color: var(--hrm-tone-wait); }
    .ok { color: var(--hrm-tone-ok); }
    .bad { color: var(--hrm-tone-bad); }
    .neutral { color: var(--mat-sys-on-surface-variant); }
  `,
})
export class StatusBadge {
  readonly status = input.required<string>();
  readonly tone = computed<Tone>(() => TONES[this.status()] ?? 'neutral');
}
