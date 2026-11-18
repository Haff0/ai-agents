import { DatePipe } from '@angular/common';
import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { MatSelectModule } from '@angular/material/select';
import { RouterLink } from '@angular/router';
import type {
  Hrm_Application_Features_WorkRequests_GetWorkRequest_WorkRequestDto as WorkRequestDto,
  Hrm_Domain_Tasks_WorkRequestStatus as WorkRequestStatus,
} from '@hrm/api';
import { ApiService } from '../../core/api.service';
import { describeError } from '../../core/api-error';
import { SessionService } from '../../core/session.service';
import { StatusBadge } from '../../shared/status-badge';

export const WORK_REQUEST_STATUSES: readonly WorkRequestStatus[] = [
  'Queued',
  'Running',
  'AwaitingApproval',
  'Completed',
  'Failed',
  'Cancelling',
  'Cancelled',
];

const PAGE_SIZE = 20;

@Component({
  selector: 'hrm-work-request-list-page',
  imports: [
    DatePipe,
    FormsModule,
    MatButtonModule,
    MatFormFieldModule,
    MatProgressBarModule,
    MatSelectModule,
    RouterLink,
    StatusBadge,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <header class="page-head">
      <h1>Yêu cầu</h1>
      <div class="filters">
        <mat-form-field appearance="outline" subscriptSizing="dynamic">
          <mat-label>Trạng thái</mat-label>
          <mat-select [(ngModel)]="status" (selectionChange)="reload()" name="status">
            <mat-option [value]="null">Tất cả</mat-option>
            @for (s of statuses; track s) {
              <mat-option [value]="s">{{ s }}</mat-option>
            }
          </mat-select>
        </mat-form-field>
        <mat-form-field appearance="outline" subscriptSizing="dynamic">
          <mat-label>Project</mat-label>
          <mat-select [(ngModel)]="projectId" (selectionChange)="reload()" name="project">
            <mat-option [value]="null">Mọi project được phép đọc</mat-option>
            @for (p of session.projects(); track p.id) {
              <mat-option [value]="p.id">{{ p.name }}</mat-option>
            }
          </mat-select>
        </mat-form-field>
        <button mat-stroked-button type="button" (click)="reload()" [disabled]="loading()">Tải lại</button>
      </div>
    </header>

    @if (loading()) {
      <mat-progress-bar mode="indeterminate" aria-label="Đang tải" />
    }
    @if (error()) {
      <p class="error" role="alert">{{ error() }}</p>
    }

    <ul class="cards" aria-label="Danh sách yêu cầu">
      @for (w of items(); track w.id) {
        <li class="card">
          <div class="row">
            <a class="title" [routerLink]="['/requests', w.id]">{{ w.title || '(không tiêu đề)' }}</a>
            <hrm-status-badge [status]="w.status ?? 'Unknown'" />
          </div>
          @if (w.summary) {
            <p class="summary">{{ w.summary }}</p>
          }
          <div class="meta">
            <span>Cập nhật {{ w.updatedUtc | date: 'yyyy-MM-dd HH:mm' }}</span>
            @if (w.source) {
              <span>Nguồn: {{ w.source }}</span>
            }
            @if (w.pullRequestNumber) {
              <span>PR #{{ w.pullRequestNumber }} {{ w.pullRequestState }}</span>
            }
          </div>
        </li>
      } @empty {
        @if (!loading() && !error()) {
          <li class="empty">Không có yêu cầu nào khớp bộ lọc.</li>
        }
      }
    </ul>

    <nav class="pager" aria-label="Phân trang">
      <button mat-stroked-button type="button" (click)="previous()" [disabled]="loading() || pageIndex() === 0">
        Trang trước
      </button>
      <span>Trang {{ pageIndex() + 1 }}</span>
      <button mat-stroked-button type="button" (click)="next()" [disabled]="loading() || !nextCursor()">
        Trang sau
      </button>
    </nav>
  `,
  styles: `
    .page-head { display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: 1rem; }
    h1 { margin: 0; }
    .filters { display: flex; flex-wrap: wrap; gap: 0.75rem; align-items: center; }
    .filters mat-form-field { min-width: 12rem; }
    .cards { list-style: none; padding: 0; margin: 1rem 0; display: grid; gap: 0.75rem; }
    .card { padding: 0.75rem 1rem; border-radius: 12px; background: var(--mat-sys-surface-container);
      border: 1px solid var(--mat-sys-outline-variant); }
    .row { display: flex; justify-content: space-between; gap: 0.75rem; align-items: baseline; }
    .title { font-weight: 600; overflow-wrap: anywhere; color: var(--mat-sys-primary); }
    .summary { margin: 0.35rem 0; white-space: pre-wrap; overflow-wrap: anywhere; }
    .meta { display: flex; flex-wrap: wrap; gap: 0.25rem 1rem; font-size: 0.85rem; color: var(--mat-sys-on-surface-variant); }
    .pager { display: flex; justify-content: center; align-items: center; gap: 1rem; }
    .empty { padding: 1rem; text-align: center; color: var(--mat-sys-on-surface-variant); }
    .error { color: var(--mat-sys-error); }
  `,
})
export class WorkRequestListPage implements OnInit {
  private readonly api = inject(ApiService);
  protected readonly session = inject(SessionService);

  readonly statuses = WORK_REQUEST_STATUSES;
  status: WorkRequestStatus | null = null;
  projectId: string | null = null;

  readonly items = signal<readonly WorkRequestDto[]>([]);
  readonly loading = signal(false);
  readonly error = signal<string | null>(null);
  readonly nextCursor = signal<string | null>(null);
  readonly pageIndex = signal(0);
  /** Cursor đã dùng để mở từng trang (trang 0 = không cursor) để quay lại trang trước. */
  private cursors: (string | undefined)[] = [undefined];
  private requestSeq = 0;

  ngOnInit(): void {
    void this.load(undefined);
  }

  reload(): void {
    this.cursors = [undefined];
    this.pageIndex.set(0);
    void this.load(undefined);
  }

  next(): void {
    const cursor = this.nextCursor();
    if (!cursor) return;
    this.cursors[this.pageIndex() + 1] = cursor;
    this.pageIndex.update((i) => i + 1);
    void this.load(cursor);
  }

  previous(): void {
    if (this.pageIndex() === 0) return;
    this.pageIndex.update((i) => i - 1);
    void this.load(this.cursors[this.pageIndex()]);
  }

  async load(cursor: string | undefined): Promise<void> {
    const seq = ++this.requestSeq;
    this.loading.set(true);
    this.error.set(null);
    try {
      const page = await this.api.request('GET /api/v1/work-requests', {
        path: {},
        query: { limit: PAGE_SIZE, ...(cursor ? { cursor } : {}), ...(this.status ? { status: this.status } : {}) },
        ...(this.projectId ? { headers: { 'X-Project-Id': this.projectId } } : {}),
      });
      if (seq !== this.requestSeq) return; // một lần tải mới hơn đã bắt đầu
      this.items.set(page.items);
      this.nextCursor.set(page.nextCursor);
    } catch (e) {
      if (seq !== this.requestSeq) return;
      this.items.set([]);
      this.nextCursor.set(null);
      this.error.set(describeError(e));
    } finally {
      if (seq === this.requestSeq) this.loading.set(false);
    }
  }
}
