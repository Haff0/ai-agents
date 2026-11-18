import { DatePipe } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  computed,
  effect,
  inject,
  input,
  signal,
  untracked,
} from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { RouterLink } from '@angular/router';
import type {
  Hrm_Application_Abstractions_Diagnostics_TranscriptEvent as TranscriptEvent,
  Hrm_Contracts_WorkRequests_DispatchReportInfo as DispatchReportInfo,
  Hrm_Application_Features_WorkRequests_GetWorkRequest_WorkRequestResultDto as WorkRequestResultDto,
} from '@hrm/api';
import { Subscription } from 'rxjs';
import { ApiService } from '../../core/api.service';
import { describeError, isStatus } from '../../core/api-error';
import { SseEvent } from '../../core/sse-parser';
import { SseService } from '../../core/sse.service';
import { PatchViewer } from '../../shared/patch-viewer';
import { DispatchDagComponent } from '../dispatch/dispatch-dag.component';
import { StatusBadge } from '../../shared/status-badge';

const TERMINAL = new Set(['Completed', 'Failed', 'Cancelled']);
const CANCELLABLE = new Set(['Queued', 'Running', 'AwaitingApproval']);
const RETRYABLE = new Set(['Failed', 'Cancelled']);
const MAX_PATCH_BYTES = 1_000_000;
const MAX_RESUBSCRIBE = 3;

interface Panel<T> {
  readonly loading: boolean;
  readonly error?: string;
  readonly value?: T;
  readonly note?: string;
}

function without<T>(map: Readonly<Record<string, T>>, key: string): Readonly<Record<string, T>> {
  const copy = { ...map };
  delete copy[key];
  return copy;
}

/** Chỉ dựng link cho URL http(s); Angular cũng tự chặn `javascript:` nhưng ở đây chặn sớm và rõ ràng. */
export function safeHttpUrl(url: string | null | undefined): string | null {
  return url && /^https?:\/\//i.test(url) ? url : null;
}

@Component({
  selector: 'hrm-work-request-detail-page',
  imports: [DatePipe, DispatchDagComponent, MatButtonModule, MatProgressBarModule, PatchViewer, RouterLink, StatusBadge],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <a routerLink="/requests" class="back">← Danh sách yêu cầu</a>

    @if (loading() && !result()) {
      <mat-progress-bar mode="indeterminate" aria-label="Đang tải" />
    }
    @if (error()) {
      <p class="error" role="alert">{{ error() }}</p>
    }

    @if (result(); as r) {
      <header class="head">
        <div>
          <h1>{{ r.title || '(không tiêu đề)' }}</h1>
          <div class="sub">
            <hrm-status-badge [status]="status() ?? 'Unknown'" />
            <span class="live" [class.on]="following()" aria-live="polite">
              {{ following() ? 'Đang theo dõi realtime' : 'Không theo dõi realtime' }}
            </span>
          </div>
        </div>
        <div class="actions">
          @if (canCancel()) {
            <button mat-stroked-button type="button" (click)="cancel()" [disabled]="busy()">Huỷ</button>
          }
          @if (canRetry()) {
            <button mat-flat-button type="button" (click)="retry()" [disabled]="busy()">Chạy lại</button>
          }
        </div>
      </header>
      @if (actionMessage()) {
        <p class="note" role="status">{{ actionMessage() }}</p>
      }

      @if (summary()) {
        <section aria-labelledby="sum-h">
          <h2 id="sum-h">Tóm tắt</h2>
          <p class="text-block">{{ summary() }}</p>
        </section>
      }

      <section aria-labelledby="info-h">
        <h2 id="info-h">Thông tin</h2>
        <dl class="info">
          <dt>Id</dt><dd><code>{{ r.id }}</code></dd>
          @if (r.mode) { <dt>Chế độ</dt><dd>{{ r.mode }}</dd> }
          @if (r.source) { <dt>Nguồn</dt><dd>{{ r.source }}</dd> }
          @if (r.repoUrl) { <dt>Repo</dt><dd class="wrap">{{ r.repoUrl }} @if (r.branch) { ({{ r.branch }}) }</dd> }
          @if (r.externalRef?.key) { <dt>Issue</dt><dd>{{ r.externalRef?.system }} {{ r.externalRef?.key }}</dd> }
          @if (r.pullRequestNumber) {
            <dt>Pull request</dt>
            <dd>
              @if (prUrl(); as url) {
                <a [href]="url" target="_blank" rel="noopener noreferrer">#{{ r.pullRequestNumber }}</a>
              } @else {
                #{{ r.pullRequestNumber }}
              }
              {{ r.pullRequestState }}
            </dd>
          }
        </dl>
      </section>

      @if (r.repositories?.length) {
        <section aria-labelledby="repo-h">
          <h2 id="repo-h">Repository</h2>
          <ul class="plain">
            @for (repo of r.repositories; track repo.alias) {
              <li>
                <strong>{{ repo.alias }}</strong> · {{ repo.role }} · <hrm-status-badge [status]="repo.state ?? 'Unknown'" />
                @if (repo.dependsOn?.length) { <span> · phụ thuộc: {{ repo.dependsOn?.join(', ') }}</span> }
              </li>
            }
          </ul>
        </section>
      }

      @if (dispatch(); as report) {
        <section aria-labelledby="dag-h">
          <h2 id="dag-h">DAG dispatch</h2>
          <hrm-dispatch-dag [report]="report" />
        </section>
      }

      <section aria-labelledby="runs-h">
        <h2 id="runs-h">Các lần chạy AI ({{ r.runs?.length ?? 0 }})</h2>
        <ol class="timeline">
          @for (run of r.runs ?? []; track run.id) {
            <li class="run">
              <div class="run-head">
                <hrm-status-badge [status]="run.status ?? 'Unknown'" />
                <span class="mono">{{ run.cli }} · {{ run.model }} · {{ run.tier }}</span>
                @if (run.packageId) { <span>package {{ run.packageId }}</span> }
                @if (run.runKind) { <span>{{ run.runKind }}</span> }
              </div>
              <div class="meta">
                Bắt đầu {{ run.startedUtc | date: 'yyyy-MM-dd HH:mm:ss' }}
                @if (run.endedUtc) { · Kết thúc {{ run.endedUtc | date: 'yyyy-MM-dd HH:mm:ss' }} }
                @if (run.failureKind) { · Lỗi: {{ run.failureKind }} }
              </div>
              @if (run.errorMessage) {
                <p class="text-block small">{{ run.errorMessage }}</p>
              }
              @if (run.id; as runId) {
                <div class="run-actions">
                  <button mat-button type="button" (click)="toggleTranscript(runId)"
                    [attr.aria-expanded]="!!transcripts()[runId]">Transcript</button>
                  <button mat-button type="button" (click)="togglePatch(runId)"
                    [attr.aria-expanded]="!!patches()[runId]">Patch</button>
                </div>
                @if (transcripts()[runId]; as t) {
                  @if (t.loading) { <mat-progress-bar mode="indeterminate" aria-label="Đang tải transcript" /> }
                  @if (t.error) { <p class="error">{{ t.error }}</p> }
                  @if (t.value; as items) {
                    <pre class="log" tabindex="0" aria-label="Transcript">@for (e of items; track e.seq) {<span class="kind">[{{ e.kind }}]</span> {{ e.text }}
}</pre>
                  }
                  @if (t.note) { <p class="note">{{ t.note }}</p> }
                }
                @if (patches()[runId]; as p) {
                  @if (p.loading) { <mat-progress-bar mode="indeterminate" aria-label="Đang tải patch" /> }
                  @if (p.error) { <p class="error">{{ p.error }}</p> }
                  @if (p.value !== undefined) { <hrm-patch-viewer [patch]="p.value" label="Patch của lần chạy" /> }
                  @if (p.note) { <p class="note">{{ p.note }}</p> }
                }
              }
            </li>
          } @empty {
            <li class="meta">Chưa có lần chạy nào.</li>
          }
        </ol>
      </section>

      @if (r.reviewRounds?.length) {
        <section aria-labelledby="rev-h">
          <h2 id="rev-h">Vòng review PR</h2>
          <ul class="plain">
            @for (round of r.reviewRounds; track round.id) {
              <li>#{{ round.index }} · {{ round.triggerKind }} · <hrm-status-badge [status]="round.state ?? 'Unknown'" /> · {{ round.outcome }}</li>
            }
          </ul>
        </section>
      }
    }
  `,
  styles: `
    .back { display: inline-block; margin-bottom: 0.75rem; }
    .head { display: flex; flex-wrap: wrap; justify-content: space-between; gap: 1rem; align-items: flex-start; }
    h1 { margin: 0 0 0.35rem; overflow-wrap: anywhere; }
    h2 { font-size: 1.1rem; margin: 1.25rem 0 0.5rem; }
    .sub { display: flex; flex-wrap: wrap; gap: 0.75rem; align-items: center; }
    .live { font-size: 0.85rem; color: var(--mat-sys-on-surface-variant); }
    .live.on { color: var(--hrm-tone-ok); }
    .actions { display: flex; gap: 0.5rem; }
    .text-block { white-space: pre-wrap; overflow-wrap: anywhere; margin: 0.25rem 0; }
    .small { font-size: 0.85rem; }
    .info { display: grid; grid-template-columns: max-content 1fr; gap: 0.25rem 1rem; margin: 0; }
    .info dt { font-weight: 600; }
    .info dd { margin: 0; overflow-wrap: anywhere; }
    .plain { padding-left: 1.2rem; }
    .timeline { list-style: none; padding: 0; display: grid; gap: 0.75rem; }
    .run { border-left: 3px solid var(--mat-sys-outline-variant); padding: 0.25rem 0 0.25rem 0.75rem; }
    .run-head { display: flex; flex-wrap: wrap; gap: 0.5rem 0.75rem; align-items: center; }
    .mono, code { font-family: ui-monospace, Consolas, monospace; }
    .meta { font-size: 0.85rem; color: var(--mat-sys-on-surface-variant); margin-top: 0.2rem; }
    .run-actions { display: flex; gap: 0.25rem; }
    .log { white-space: pre-wrap; overflow-wrap: anywhere; max-height: 28rem; overflow: auto; font-size: 0.8rem;
      padding: 0.5rem 0.75rem; border-radius: 8px; background: var(--mat-sys-surface-container-high); }
    .kind { color: var(--mat-sys-on-surface-variant); }
    .error { color: var(--mat-sys-error); }
    .note { color: var(--mat-sys-on-surface-variant); }
    .wrap { overflow-wrap: anywhere; }
  `,
})
export class WorkRequestDetailPage {
  private readonly api = inject(ApiService);
  private readonly sse = inject(SseService);

  readonly id = input.required<string>();

  readonly result = signal<WorkRequestResultDto | null>(null);
  readonly loading = signal(false);
  readonly error = signal<string | null>(null);
  readonly following = signal(false);
  readonly busy = signal(false);
  readonly actionMessage = signal<string | null>(null);
  readonly transcripts = signal<Readonly<Record<string, Panel<readonly TranscriptEvent[]>>>>({});
  readonly patches = signal<Readonly<Record<string, Panel<string>>>>({});
  readonly dispatch = signal<DispatchReportInfo | null>(null);

  private readonly liveStatus = signal<string | null>(null);
  private readonly liveSummary = signal<string | null>(null);
  readonly status = computed(() => this.liveStatus() ?? this.result()?.status ?? null);
  readonly summary = computed(() => this.liveSummary() ?? this.result()?.summary ?? null);
  readonly canCancel = computed(() => CANCELLABLE.has(this.status() ?? ''));
  readonly canRetry = computed(() => RETRYABLE.has(this.status() ?? ''));
  readonly prUrl = computed(() => safeHttpUrl(this.result()?.pullRequestUrl));

  private subscription: Subscription | null = null;
  private reloadTimer: ReturnType<typeof setTimeout> | null = null;
  private resubscribes = 0;
  private loadSeq = 0;

  constructor() {
    effect(() => {
      const id = this.id();
      untracked(() => void this.open(id));
    });
    inject(DestroyRef).onDestroy(() => {
      this.stopFollowing();
      if (this.reloadTimer) clearTimeout(this.reloadTimer);
    });
  }

  private async open(id: string): Promise<void> {
    this.stopFollowing();
    this.result.set(null);
    this.transcripts.set({});
    this.patches.set({});
    this.dispatch.set(null);
    this.resubscribes = 0;
    await this.load(id);
    void this.loadDispatch(id);
    if (this.result() && !TERMINAL.has(this.status() ?? '')) this.follow(id);
  }

  async load(id = this.id()): Promise<void> {
    const seq = ++this.loadSeq;
    this.loading.set(true);
    try {
      const r = await this.api.request('GET /api/v1/work-requests/{id}', { path: { id } });
      if (seq !== this.loadSeq) return;
      this.result.set(r);
      this.liveStatus.set(null);
      this.liveSummary.set(null);
      this.error.set(null);
    } catch (e) {
      if (seq !== this.loadSeq) return;
      this.error.set(isStatus(e, 404) ? 'Không tìm thấy yêu cầu (hoặc bạn không có quyền xem).' : describeError(e));
    } finally {
      if (seq === this.loadSeq) this.loading.set(false);
    }
  }

  /** Báo cáo dispatch chỉ có ở anchor WorkRequest của lệnh dispatch (plan 003); 404 = không phải dispatch, ẩn DAG. */
  async loadDispatch(id = this.id()): Promise<void> {
    try {
      const report = await this.api.request('GET /api/v1/work-requests/{id}/dispatch-report', { path: { id } });
      if (id === this.id()) this.dispatch.set(report);
    } catch (e) {
      if (id === this.id()) this.dispatch.set(null);
      if (!isStatus(e, 404)) this.actionMessage.set('Không tải được DAG dispatch: ' + describeError(e));
    }
  }

  follow(id = this.id()): void {
    if (this.subscription) return;
    this.following.set(true);
    this.subscription = this.sse.stream(id).subscribe({
      next: (event) => this.onEvent(event),
      error: (e: unknown) => {
        this.subscription = null;
        this.following.set(false);
        this.actionMessage.set('Mất kết nối realtime: ' + describeError(e));
      },
      complete: () => {
        this.subscription = null;
        this.following.set(false);
        void this.loadDispatch(id);
        void this.load(id).then(() => {
          // Stream có thể bị proxy cắt trước khi request kết thúc: theo dõi lại vài lần.
          if (!TERMINAL.has(this.status() ?? '') && this.resubscribes++ < MAX_RESUBSCRIBE) this.follow(id);
        });
      },
    });
  }

  private stopFollowing(): void {
    this.subscription?.unsubscribe();
    this.subscription = null;
    this.following.set(false);
  }

  private onEvent(event: SseEvent): void {
    if (event.event === 'status') {
      try {
        const data = JSON.parse(event.data) as { status?: string; summary?: string | null };
        if (data.status) this.liveStatus.set(data.status);
        if (data.summary !== undefined) this.liveSummary.set(data.summary);
      } catch {
        /* event hỏng: bỏ qua, lần tải lại sau sẽ sửa */
      }
    }
    // provider/repair/candidate/review và status đều làm đổi chi tiết: tải lại, gộp nhiều event liền nhau.
    if (this.reloadTimer) clearTimeout(this.reloadTimer);
    this.reloadTimer = setTimeout(() => {
      this.reloadTimer = null;
      void this.load();
    }, 400);
  }

  async cancel(): Promise<void> {
    await this.act('Đã gửi yêu cầu huỷ.', () =>
      this.api.request('POST /api/v1/work-requests/{id}/cancel', { path: { id: this.id() } }),
    );
  }

  async retry(): Promise<void> {
    await this.act('Đã đưa yêu cầu vào hàng đợi chạy lại.', () =>
      this.api.request('POST /api/v1/work-requests/{id}/retry', { path: { id: this.id() }, query: { mode: 'Requeue' } }),
    );
    this.resubscribes = 0;
    if (!TERMINAL.has(this.status() ?? '')) this.follow();
  }

  private async act(done: string, call: () => Promise<unknown>): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.actionMessage.set(null);
    try {
      await call();
      this.actionMessage.set(done);
      await this.load();
    } catch (e) {
      this.actionMessage.set(
        isStatus(e, 409) ? 'Trạng thái hiện tại không cho phép thao tác này. ' + describeError(e) : describeError(e),
      );
    } finally {
      this.busy.set(false);
    }
  }

  async toggleTranscript(runId: string): Promise<void> {
    if (this.transcripts()[runId]) {
      this.transcripts.update((m) => without(m, runId));
      return;
    }
    this.transcripts.update((m) => ({ ...m, [runId]: { loading: true } }));
    let panel: Panel<readonly TranscriptEvent[]>;
    try {
      const page = await this.api.request('GET /api/v1/work-requests/{id}/runs/{runId}/transcript', {
        path: { id: this.id(), runId },
        query: { after: 0, take: 200 },
      });
      const items = page && 'items' in page ? (page.items ?? []) : [];
      const more = page && 'hasMore' in page && page.hasMore;
      panel = {
        loading: false,
        value: items,
        ...(items.length === 0 ? { note: 'Transcript trống.' } : more ? { note: 'Chỉ hiện 200 dòng đầu.' } : {}),
      };
    } catch (e) {
      panel = isStatus(e, 404)
        ? { loading: false, note: 'Không có transcript (lưu vết chạy chưa bật hoặc đã hết hạn lưu giữ).' }
        : { loading: false, error: describeError(e) };
    }
    if (this.transcripts()[runId]) this.transcripts.update((m) => ({ ...m, [runId]: panel }));
  }

  async togglePatch(runId: string): Promise<void> {
    if (this.patches()[runId]) {
      this.patches.update((m) => without(m, runId));
      return;
    }
    this.patches.update((m) => ({ ...m, [runId]: { loading: true } }));
    let panel: Panel<string>;
    try {
      const blob = await this.api.request('GET /api/v1/work-requests/{id}/runs/{runId}/artifacts/{name}', {
        path: { id: this.id(), runId, name: 'changes.patch' },
      });
      const truncated = blob.size > MAX_PATCH_BYTES;
      const text = await (truncated ? blob.slice(0, MAX_PATCH_BYTES) : blob).text();
      panel = {
        loading: false,
        value: text,
        ...(truncated ? { note: `Patch lớn, chỉ hiện ${MAX_PATCH_BYTES.toLocaleString('vi-VN')} byte đầu.` } : {}),
      };
    } catch (e) {
      panel = isStatus(e, 404)
        ? { loading: false, note: 'Lần chạy này không có patch (hoặc lưu vết chạy chưa bật).' }
        : { loading: false, error: describeError(e) };
    }
    if (this.patches()[runId]) this.patches.update((m) => ({ ...m, [runId]: panel }));
  }
}
