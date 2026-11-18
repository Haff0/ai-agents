import { DecimalPipe } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  ElementRef,
  InjectionToken,
  OnInit,
  afterRenderEffect,
  inject,
  signal,
  viewChild,
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { MatSelectModule } from '@angular/material/select';
import type { Hrm_Application_Features_Cost_CostReport as CostReport } from '@hrm/api';
import { BarController, BarElement, CategoryScale, Chart, LinearScale, Tooltip } from 'chart.js';
import { ApiService } from '../../core/api.service';
import { describeError } from '../../core/api-error';
import { SessionService } from '../../core/session.service';

Chart.register(BarController, BarElement, CategoryScale, LinearScale, Tooltip);

export const GROUP_BY = ['model', 'plan', 'day', 'cli', 'tier', 'project'] as const;
export type GroupBy = (typeof GROUP_BY)[number];
const MAX_DAYS = 366; // CostController.MaxDays

/** Vẽ biểu đồ; test thay bằng hàm giả vì jsdom không có canvas. Trả hàm huỷ. */
export const COST_CHART = new InjectionToken<(canvas: HTMLCanvasElement, labels: string[], values: number[]) => () => void>(
  'COST_CHART',
  {
    providedIn: 'root',
    factory: () => (canvas, labels, values) => {
      const css = getComputedStyle(canvas);
      const color = css.getPropertyValue('--mat-sys-primary').trim() || '#3367d6';
      const text = css.getPropertyValue('--mat-sys-on-surface').trim() || '#1f1f1f';
      const grid = css.getPropertyValue('--mat-sys-outline-variant').trim() || '#c4c7c5';
      const chart = new Chart(canvas, {
        type: 'bar',
        data: { labels, datasets: [{ label: 'USD', data: values, backgroundColor: color, borderRadius: 4 }] },
        options: {
          responsive: true,
          maintainAspectRatio: false,
          animation: false,
          plugins: { tooltip: { callbacks: { label: (c) => `${Number(c.parsed.y).toFixed(4)} USD` } } },
          scales: {
            x: { ticks: { color: text }, grid: { color: grid } },
            y: { beginAtZero: true, ticks: { color: text }, grid: { color: grid } },
          },
        },
      });
      return () => chart.destroy();
    },
  },
);

function isoDate(d: Date): string {
  return d.toISOString().slice(0, 10);
}

@Component({
  selector: 'hrm-cost-page',
  imports: [DecimalPipe, FormsModule, MatButtonModule, MatFormFieldModule, MatInputModule, MatProgressBarModule, MatSelectModule],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <h1>Chi phí</h1>
    <form class="filters" (ngSubmit)="load()">
      <mat-form-field appearance="outline" subscriptSizing="dynamic">
        <mat-label>Nhóm theo</mat-label>
        <mat-select [(ngModel)]="groupBy" name="groupBy">
          @for (g of groups; track g) { <mat-option [value]="g">{{ g }}</mat-option> }
        </mat-select>
      </mat-form-field>
      <mat-form-field appearance="outline" subscriptSizing="dynamic">
        <mat-label>Từ ngày (UTC)</mat-label>
        <input matInput type="date" name="from" [(ngModel)]="from" required />
      </mat-form-field>
      <mat-form-field appearance="outline" subscriptSizing="dynamic">
        <mat-label>Đến ngày (UTC)</mat-label>
        <input matInput type="date" name="to" [(ngModel)]="to" required />
      </mat-form-field>
      <mat-form-field appearance="outline" subscriptSizing="dynamic">
        <mat-label>Project</mat-label>
        <mat-select [(ngModel)]="projectId" name="project">
          <mat-option [value]="null">Mọi project được phép đọc</mat-option>
          @for (p of session.projects(); track p.id) { <mat-option [value]="p.id">{{ p.name }}</mat-option> }
        </mat-select>
      </mat-form-field>
      <button mat-flat-button type="submit" [disabled]="loading()">Xem</button>
    </form>

    @if (loading()) { <mat-progress-bar mode="indeterminate" aria-label="Đang tải" /> }
    @if (error()) { <p class="error" role="alert">{{ error() }}</p> }

    @if (report(); as r) {
      <section class="totals" aria-label="Tổng">
        <div><span class="k">Tổng chi phí</span><span class="v total">{{ r.totalCostUsd | number: '1.2-6' }} USD</span></div>
        <div><span class="k">Số lần chạy</span><span class="v">{{ r.runs }} ({{ r.pricedRuns }} có giá)</span></div>
        <div><span class="k">Token vào / ra</span><span class="v">{{ r.inputTokens | number }} / {{ r.outputTokens | number }}</span></div>
      </section>
      @if (r.truncated) {
        <p class="note" role="note">Kết quả bị cắt vì quá nhiều run trong khoảng này; thu hẹp khoảng ngày.</p>
      }
      <div class="chart">
        <canvas #chart role="img" [attr.aria-label]="chartLabel()"></canvas>
      </div>
      <table class="groups">
        <caption>Chi phí theo {{ r.groupBy }}</caption>
        <thead>
          <tr><th scope="col">{{ r.groupBy }}</th><th scope="col">USD</th><th scope="col">Run</th><th scope="col">Token vào</th><th scope="col">Token ra</th></tr>
        </thead>
        <tbody>
          @for (g of r.groups ?? []; track g.key) {
            <tr>
              <th scope="row">{{ g.key }}</th>
              <td>{{ g.costUsd | number: '1.2-6' }}</td>
              <td>{{ g.runs }}</td>
              <td>{{ g.inputTokens | number }}</td>
              <td>{{ g.outputTokens | number }}</td>
            </tr>
          } @empty {
            <tr><td colspan="5">Không có run nào trong khoảng này.</td></tr>
          }
        </tbody>
      </table>
    }
  `,
  styles: `
    h1 { margin: 0 0 0.75rem; }
    .filters { display: flex; flex-wrap: wrap; gap: 0.75rem; align-items: center; }
    .filters mat-form-field { min-width: 10rem; }
    .totals { display: grid; grid-template-columns: repeat(auto-fit, minmax(12rem, 1fr)); gap: 0.75rem; margin: 1rem 0; }
    .totals div { padding: 0.75rem 1rem; border-radius: 12px; background: var(--mat-sys-surface-container); display: grid; }
    .k { font-size: 0.85rem; color: var(--mat-sys-on-surface-variant); }
    .v { font-size: 1.25rem; font-weight: 600; }
    .chart { position: relative; height: 18rem; margin: 1rem 0; }
    .groups { width: 100%; border-collapse: collapse; font-size: 0.9rem; display: block; overflow-x: auto; }
    .groups caption { text-align: left; font-weight: 600; margin-bottom: 0.5rem; }
    .groups th, .groups td { padding: 0.4rem 0.6rem; border-bottom: 1px solid var(--mat-sys-outline-variant); text-align: right; }
    .groups th[scope='row'], .groups thead th:first-child { text-align: left; overflow-wrap: anywhere; }
    .error { color: var(--mat-sys-error); }
    .note { color: var(--hrm-tone-wait); }
  `,
})
export class CostPage implements OnInit {
  private readonly api = inject(ApiService);
  protected readonly session = inject(SessionService);
  private readonly drawChart = inject(COST_CHART);
  private readonly canvas = viewChild<ElementRef<HTMLCanvasElement>>('chart');

  readonly groups = GROUP_BY;
  groupBy: GroupBy = 'model';
  from = isoDate(new Date(Date.now() - 30 * 86_400_000));
  to = isoDate(new Date());
  projectId: string | null = null;

  readonly report = signal<CostReport | null>(null);
  readonly loading = signal(false);
  readonly error = signal<string | null>(null);
  private disposeChart: (() => void) | null = null;

  constructor() {
    afterRenderEffect(() => {
      const report = this.report();
      const canvas = this.canvas()?.nativeElement;
      this.disposeChart?.();
      this.disposeChart = null;
      if (!report || !canvas) return;
      const groups = report.groups ?? [];
      this.disposeChart = this.drawChart(
        canvas,
        groups.map((g) => g.key ?? ''),
        groups.map((g) => g.costUsd ?? 0),
      );
    });
    inject(DestroyRef).onDestroy(() => this.disposeChart?.());
  }

  ngOnInit(): void {
    void this.load();
  }

  chartLabel(): string {
    const r = this.report();
    if (!r) return 'Biểu đồ chi phí';
    const top = [...(r.groups ?? [])].sort((a, b) => (b.costUsd ?? 0) - (a.costUsd ?? 0)).slice(0, 3);
    return `Biểu đồ cột chi phí theo ${r.groupBy}: ` + top.map((g) => `${g.key} ${(g.costUsd ?? 0).toFixed(2)} USD`).join(', ');
  }

  async load(): Promise<void> {
    const from = new Date(`${this.from}T00:00:00Z`);
    const to = new Date(`${this.to}T23:59:59.999Z`);
    if (Number.isNaN(from.getTime()) || Number.isNaN(to.getTime()) || from >= to) {
      this.error.set('Khoảng ngày không hợp lệ: "từ ngày" phải trước "đến ngày".');
      return;
    }
    if ((to.getTime() - from.getTime()) / 86_400_000 > MAX_DAYS) {
      this.error.set(`Khoảng ngày tối đa ${MAX_DAYS} ngày.`);
      return;
    }
    this.loading.set(true);
    this.error.set(null);
    try {
      const result = await this.api.request('GET /api/v1/reports/cost', {
        path: {},
        query: { groupBy: this.groupBy, from: from.toISOString(), to: to.toISOString(), format: 'json' },
        ...(this.projectId ? { headers: { 'X-Project-Id': this.projectId } } : {}),
      });
      if (typeof result === 'string') throw new Error('Unexpected markdown response.');
      this.report.set(result);
    } catch (e) {
      this.report.set(null);
      this.error.set(describeError(e));
    } finally {
      this.loading.set(false);
    }
  }
}
