import { DatePipe } from '@angular/common';
import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { RouterLink } from '@angular/router';
import type {
  Hrm_Application_Features_Approvals_ApprovalInfo as ApprovalInfo,
  Hrm_Application_Features_WorkRequests_GetWorkRequest_WorkRequestDto as WorkRequestDto,
} from '@hrm/api';
import { ApiService } from '../../core/api.service';
import { describeError, isStatus } from '../../core/api-error';

/** Mã ở đầu summary của request bị chặn vì vượt ngân sách (BudgetExceededException.Code, plan 007). */
export const BUDGET_EXCEEDED = 'BudgetExceeded';
const LIMIT = 50;

interface ApprovalItem {
  readonly request: WorkRequestDto;
  readonly approval?: ApprovalInfo;
  readonly error?: string;
}

@Component({
  selector: 'hrm-approval-queue-page',
  imports: [DatePipe, FormsModule, MatButtonModule, MatFormFieldModule, MatInputModule, MatProgressBarModule, RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <header class="page-head">
      <h1>Cần người duyệt</h1>
      <button mat-stroked-button type="button" (click)="load()" [disabled]="loading()">Tải lại</button>
    </header>
    @if (loading()) {
      <mat-progress-bar mode="indeterminate" aria-label="Đang tải" />
    }
    @if (error()) {
      <p class="error" role="alert">{{ error() }}</p>
    }
    @if (message()) {
      <p class="note" role="status">{{ message() }}</p>
    }

    <section aria-labelledby="gate-h">
      <h2 id="gate-h">Cổng duyệt plan/diff ({{ approvals().length }})</h2>
      @for (item of approvals(); track item.request.id) {
        <article class="card">
          <div class="row">
            <a class="title" [routerLink]="['/requests', item.request.id]">{{ item.request.title || '(không tiêu đề)' }}</a>
            @if (item.approval; as a) {
              <span class="stage">Giai đoạn {{ a.stage }} · hết hạn {{ a.expiresUtc | date: 'yyyy-MM-dd HH:mm' }}</span>
            }
          </div>
          @if (item.error) { <p class="error">{{ item.error }}</p> }
          @if (item.approval; as a) {
            @if (a.reasons) { <p class="text">Lý do cần duyệt: {{ a.reasons }}</p> }
            <details>
              <summary>Xem nội dung cần duyệt (snapshot)</summary>
              <pre class="snapshot" tabindex="0">{{ a.snapshot }}</pre>
            </details>
            <mat-form-field appearance="outline" class="reason" subscriptSizing="dynamic">
              <mat-label>Ghi chú / lý do (bắt buộc khi từ chối)</mat-label>
              <textarea matInput rows="2" [(ngModel)]="reasons[item.request.id!]" [name]="'reason-' + item.request.id"></textarea>
            </mat-form-field>
            <div class="actions">
              <button mat-flat-button type="button" (click)="decide(item, true)" [disabled]="busy() === item.request.id">Duyệt</button>
              <button mat-stroked-button type="button" (click)="decide(item, false)" [disabled]="busy() === item.request.id">Từ chối</button>
            </div>
          }
        </article>
      } @empty {
        @if (!loading()) { <p class="empty">Không có yêu cầu nào chờ duyệt plan/diff.</p> }
      }
    </section>

    <section aria-labelledby="budget-h">
      <h2 id="budget-h">Vượt ngân sách ({{ budget().length }})</h2>
      @for (w of budget(); track w.id) {
        <article class="card">
          <div class="row">
            <a class="title" [routerLink]="['/requests', w.id]">{{ w.title || '(không tiêu đề)' }}</a>
          </div>
          <p class="text">{{ w.summary }}</p>
          <mat-form-field appearance="outline" class="reason" subscriptSizing="dynamic">
            <mat-label>Lý do cho phép chạy tiếp</mat-label>
            <textarea matInput rows="2" [(ngModel)]="reasons[w.id!]" [name]="'budget-' + w.id"></textarea>
          </mat-form-field>
          <div class="actions">
            <button mat-flat-button type="button" (click)="approveBudget(w)" [disabled]="busy() === w.id">Cho phép vượt ngân sách</button>
          </div>
        </article>
      } @empty {
        @if (!loading()) { <p class="empty">Không có yêu cầu nào bị chặn vì ngân sách.</p> }
      }
    </section>
  `,
  styles: `
    .page-head { display: flex; justify-content: space-between; align-items: center; gap: 1rem; flex-wrap: wrap; }
    h1 { margin: 0; }
    h2 { font-size: 1.1rem; margin: 1.25rem 0 0.5rem; }
    .card { padding: 0.75rem 1rem; border-radius: 12px; margin-bottom: 0.75rem; background: var(--mat-sys-surface-container);
      border: 1px solid var(--mat-sys-outline-variant); display: grid; gap: 0.5rem; }
    .row { display: flex; flex-wrap: wrap; justify-content: space-between; gap: 0.5rem; }
    .title { font-weight: 600; overflow-wrap: anywhere; }
    .stage { font-size: 0.85rem; color: var(--mat-sys-on-surface-variant); }
    .text { margin: 0; white-space: pre-wrap; overflow-wrap: anywhere; }
    .snapshot { white-space: pre-wrap; overflow-wrap: anywhere; max-height: 24rem; overflow: auto; font-size: 0.8rem;
      padding: 0.5rem; border-radius: 8px; background: var(--mat-sys-surface-container-high); }
    .reason { width: 100%; }
    .actions { display: flex; gap: 0.5rem; flex-wrap: wrap; }
    .empty, .note { color: var(--mat-sys-on-surface-variant); }
    .error { color: var(--mat-sys-error); }
  `,
})
export class ApprovalQueuePage implements OnInit {
  private readonly api = inject(ApiService);

  readonly approvals = signal<readonly ApprovalItem[]>([]);
  readonly budget = signal<readonly WorkRequestDto[]>([]);
  readonly loading = signal(false);
  readonly error = signal<string | null>(null);
  readonly message = signal<string | null>(null);
  readonly busy = signal<string | null>(null);
  readonly reasons: Record<string, string> = {};

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.loading.set(true);
    this.error.set(null);
    try {
      const [waiting, failed] = await Promise.all([
        this.api.request('GET /api/v1/work-requests', { path: {}, query: { status: 'AwaitingApproval', limit: LIMIT } }),
        this.api.request('GET /api/v1/work-requests', { path: {}, query: { status: 'Failed', limit: LIMIT } }),
      ]);
      this.budget.set(failed.items.filter((w) => w.summary?.startsWith(BUDGET_EXCEEDED)));
      const items = await Promise.all(
        waiting.items.map(async (request): Promise<ApprovalItem> => {
          try {
            const approval = await this.api.request('GET /api/v1/work-requests/{id}/approval', { path: { id: request.id! } });
            return approval.decision === 'Pending' ? { request, approval } : { request, error: `Snapshot đã ${approval.decision}.` };
          } catch (e) {
            return { request, error: describeError(e) };
          }
        }),
      );
      this.approvals.set(items);
    } catch (e) {
      this.error.set(describeError(e));
    } finally {
      this.loading.set(false);
    }
  }

  async decide(item: ApprovalItem, approve: boolean): Promise<void> {
    const id = item.request.id!;
    const hash = item.approval?.snapshotHash;
    const reason = this.reasons[id]?.trim() || null;
    if (!hash) return;
    if (!approve && !reason) {
      this.message.set('Cần nhập lý do khi từ chối.');
      return;
    }
    await this.act(id, approve ? 'Đã duyệt, Worker sẽ chạy tiếp.' : 'Đã từ chối.', () =>
      this.api.request(approve ? 'POST /api/v1/work-requests/{id}/approve' : 'POST /api/v1/work-requests/{id}/reject', {
        path: { id },
        body: { expectedHash: hash, reason },
      }),
    );
  }

  async approveBudget(w: WorkRequestDto): Promise<void> {
    const id = w.id!;
    await this.act(id, 'Đã cho phép vượt ngân sách và đưa lại vào hàng đợi.', () =>
      this.api.request('POST /api/v1/work-requests/{id}/budget-approval', {
        path: { id },
        body: { reason: this.reasons[id]?.trim() || null },
      }),
    );
  }

  private async act(id: string, done: string, call: () => Promise<unknown>): Promise<void> {
    this.busy.set(id);
    this.message.set(null);
    try {
      await call();
      this.message.set(done);
      this.approvals.update((list) => list.filter((x) => x.request.id !== id));
      this.budget.update((list) => list.filter((x) => x.id !== id));
    } catch (e) {
      this.message.set(
        isStatus(e, 409)
          ? 'Nội dung cần duyệt đã thay đổi hoặc đã được quyết định; tải lại để xem bản mới. ' + describeError(e)
          : isStatus(e, 403)
            ? 'Bạn không có quyền thực hiện việc này. ' + describeError(e)
            : describeError(e),
      );
    } finally {
      this.busy.set(null);
    }
  }
}
