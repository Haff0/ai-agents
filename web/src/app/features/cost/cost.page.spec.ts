import { ComponentFixture, TestBed } from '@angular/core/testing';
import { FakeApi, json, problem, settle } from '../../../testing/fake-api';
import { SessionService } from '../../core/session.service';
import { COST_CHART, CostPage } from './cost.page';

const REPORT = {
  fromUtc: '2026-09-23T00:00:00Z',
  toUtc: '2026-10-23T23:59:59Z',
  groupBy: 'model',
  totalCostUsd: 1.234567,
  runs: 7,
  pricedRuns: 6,
  inputTokens: 12000,
  outputTokens: 3400,
  truncated: false,
  groups: [
    { key: 'opus', costUsd: 1.0, runs: 3, pricedRuns: 3, inputTokens: 9000, outputTokens: 3000 },
    { key: 'sonnet <b>x</b>', costUsd: 0.234567, runs: 4, pricedRuns: 3, inputTokens: 3000, outputTokens: 400 },
  ],
};

describe('CostPage', () => {
  let fake: FakeApi;
  let fixture: ComponentFixture<CostPage>;
  let charts: { labels: string[]; values: number[] }[];
  let disposed: number;
  const el = () => fixture.nativeElement as HTMLElement;

  async function create() {
    charts = [];
    disposed = 0;
    TestBed.configureTestingModule({
      imports: [CostPage],
      providers: [
        ...fake.providers(),
        {
          provide: COST_CHART,
          useValue: (_c: HTMLCanvasElement, labels: string[], values: number[]) => {
            charts.push({ labels, values });
            return () => disposed++;
          },
        },
      ],
    });
    TestBed.inject(SessionService).signIn('key');
    fixture = TestBed.createComponent(CostPage);
    fixture.detectChanges();
    await settle();
    fixture.detectChanges();
    await fixture.whenStable();
  }

  beforeEach(() => (fake = new FakeApi().on('GET', '/api/v1/reports/cost', () => json(REPORT))));

  it('shows totals and per-group numbers exactly as returned by GET /api/v1/reports/cost', async () => {
    await create();
    const query = fake.calls[0].url.searchParams;
    expect(query.get('groupBy')).toBe('model');
    expect(query.get('format')).toBe('json');
    expect(new Date(query.get('to')!).getTime() - new Date(query.get('from')!).getTime()).toBeGreaterThan(29 * 86_400_000);

    expect(el().querySelector('.total')?.textContent).toContain('1.234567 USD');
    const rows = [...el().querySelectorAll('tbody tr')].map((r) => [...r.children].map((c) => c.textContent?.trim()));
    expect(rows).toEqual([
      ['opus', '1.00', '3', '9,000', '3,000'],
      ['sonnet <b>x</b>', '0.234567', '4', '3,000', '400'],
    ]);
    expect(el().querySelector('tbody b')).toBeNull();
    expect(charts.at(-1)).toEqual({ labels: ['opus', 'sonnet <b>x</b>'], values: [1.0, 0.234567] });
    expect(el().querySelector('canvas')?.getAttribute('aria-label')).toContain('opus 1.00 USD');
  });

  it('sends the chosen grouping, range and project, and redraws the chart', async () => {
    await create();
    const page = fixture.componentInstance;
    page.groupBy = 'day';
    page.from = '2026-10-01';
    page.to = '2026-10-10';
    page.projectId = 'p1';
    await page.load();
    fixture.detectChanges();
    await fixture.whenStable();
    const call = fake.calls.at(-1)!;
    expect(call.url.searchParams.get('groupBy')).toBe('day');
    expect(call.url.searchParams.get('from')).toBe('2026-10-01T00:00:00.000Z');
    expect(call.url.searchParams.get('to')).toBe('2026-10-10T23:59:59.999Z');
    expect(call.headers.get('X-Project-Id')).toBe('p1');
    expect(disposed).toBeGreaterThan(0);
  });

  it('validates the range before calling the API and shows API errors', async () => {
    await create();
    const page = fixture.componentInstance;
    const before = fake.calls.length;
    page.from = '2026-10-10';
    page.to = '2026-10-01';
    await page.load();
    expect(fake.calls.length).toBe(before);
    expect(page.error()).toContain('Khoảng ngày không hợp lệ');

    page.from = '2024-01-01';
    page.to = '2026-01-01';
    await page.load();
    expect(page.error()).toContain('tối đa 366');

    fake.on('GET', '/api/v1/reports/cost', () => problem(400, 'request.invalid', 'groupBy must be one of'));
    page.from = '2026-10-01';
    page.to = '2026-10-02';
    await page.load();
    fixture.detectChanges();
    expect(el().querySelector('[role="alert"]')?.textContent).toContain('groupBy must be one of (HTTP 400');
  });
});
