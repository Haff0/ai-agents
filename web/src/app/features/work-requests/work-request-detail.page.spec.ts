import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { FakeApi, json, problem, settle } from '../../../testing/fake-api';
import { ControlledSse } from '../../../testing/sse-stream';
import { SessionService } from '../../core/session.service';
import { SSE_RETRY_DELAY } from '../../core/sse.service';
import { WorkRequestDetailPage, safeHttpUrl } from './work-request-detail.page';

const XSS = '<script>alert(1)</script><img src=x onerror=alert(2)>';

const detail = (extra: object = {}) => ({
  id: 'w1',
  title: 'Add feature',
  status: 'Running',
  summary: XSS,
  runs: [
    {
      id: 'r1',
      cli: 'claude',
      model: 'opus',
      tier: 'T3',
      status: 'Failed',
      startedUtc: '2026-10-23T08:00:00Z',
      errorMessage: 'boom ' + XSS,
      failureKind: 'BuildFailed',
    },
  ],
  ...extra,
});

describe('WorkRequestDetailPage', () => {
  let fake: FakeApi;
  let sse: ControlledSse;
  let fixture: ComponentFixture<WorkRequestDetailPage>;
  const el = () => fixture.nativeElement as HTMLElement;

  async function create(body: object = detail()) {
    fake.on('GET', '/api/v1/work-requests/w1', () => json(body));
    TestBed.configureTestingModule({
      imports: [WorkRequestDetailPage],
      providers: [...fake.providers(), provideRouter([]), { provide: SSE_RETRY_DELAY, useValue: () => 0 }],
    });
    TestBed.inject(SessionService).signIn('key');
    fixture = TestBed.createComponent(WorkRequestDetailPage);
    fixture.componentRef.setInput('id', 'w1');
    fixture.detectChanges();
    await settle();
    fixture.detectChanges();
  }

  beforeEach(() => {
    fake = new FakeApi();
    sse = new ControlledSse();
    fake.on('GET', '/api/v1/work-requests/w1/events', () => sse.response);
  });

  afterEach(() => fixture?.destroy());

  it('renders runs and every AI-generated field as text, never as elements', async () => {
    await create();
    expect(el().querySelector('h1')?.textContent).toContain('Add feature');
    expect(el().querySelector('.text-block')?.textContent).toBe(XSS);
    expect(el().querySelector('.run .text-block')?.textContent).toBe('boom ' + XSS);
    expect(el().querySelectorAll('script, img').length).toBe(0);
    expect(el().textContent).toContain('claude · opus · T3');
    expect(el().textContent).toContain('BuildFailed');
  });

  it('follows status events in realtime without reloading the page', async () => {
    await create();
    expect(el().querySelector('.live')?.textContent).toContain('Đang theo dõi realtime');
    sse.event('status', { id: 'w1', status: 'AwaitingApproval', summary: 'Need approval' });
    await settle();
    fixture.detectChanges();
    expect(el().querySelector('hrm-status-badge')?.textContent).toContain('AwaitingApproval');
    expect(el().querySelector('.text-block')?.textContent).toBe('Need approval');
  });

  it('does not open a stream for a terminal request', async () => {
    await create(detail({ status: 'Completed' }));
    expect(fake.calls.some((c) => c.url.pathname.endsWith('/events'))).toBe(false);
    expect(el().querySelector('.live')?.textContent).toContain('Không theo dõi');
  });

  it('cancels a running request', async () => {
    fake.on('POST', '/api/v1/work-requests/w1/cancel', () => json({ id: 'w1' }, 202));
    await create();
    const button = [...el().querySelectorAll('button')].find((b) => b.textContent?.trim() === 'Huỷ');
    button!.click();
    await settle();
    fixture.detectChanges();
    expect(fake.calls.some((c) => c.method === 'POST' && c.url.pathname === '/api/v1/work-requests/w1/cancel')).toBe(true);
    expect(el().querySelector('[role="status"]')?.textContent).toContain('Đã gửi yêu cầu huỷ');
  });

  it('retries a failed request with mode=Requeue and reports a 409 conflict', async () => {
    let retries = 0;
    fake.on('POST', '/api/v1/work-requests/w1/retry', () =>
      ++retries === 1 ? json({ id: 'w1' }, 202) : problem(409, 'work_request.invalid_state', 'Invalid state'),
    );
    await create(detail({ status: 'Failed' }));
    expect([...el().querySelectorAll('button')].some((b) => b.textContent?.trim() === 'Huỷ')).toBe(false);

    await fixture.componentInstance.retry();
    const call = fake.calls.find((c) => c.method === 'POST');
    expect(call?.url.searchParams.get('mode')).toBe('Requeue');

    await fixture.componentInstance.retry();
    fixture.detectChanges();
    expect(el().querySelector('[role="status"]')?.textContent).toContain('Trạng thái hiện tại không cho phép');
  });

  it('shows the transcript as text and a friendly note when diagnostics are off', async () => {
    let enabled = true;
    fake.on('GET', '/api/v1/work-requests/w1/runs/r1/transcript', (c) => {
      expect(c.url.searchParams.get('take')).toBe('200');
      return enabled
        ? json({ items: [{ seq: 1, kind: 'stdout', text: XSS }], hasMore: false })
        : problem(404, 'not_found', 'Not Found');
    });
    await create();
    await fixture.componentInstance.toggleTranscript('r1');
    fixture.detectChanges();
    expect(el().querySelector('.log')?.textContent).toContain('[stdout] ' + XSS);
    expect(el().querySelectorAll('script, img').length).toBe(0);

    await fixture.componentInstance.toggleTranscript('r1'); // đóng
    enabled = false;
    await fixture.componentInstance.toggleTranscript('r1');
    fixture.detectChanges();
    expect(el().textContent).toContain('Không có transcript');
  });

  it('renders changes.patch line by line with add/remove styling and no HTML', async () => {
    fake.on('GET', '/api/v1/work-requests/w1/runs/r1/artifacts/changes.patch', () =>
      new Response(`diff --git a/x b/x\n@@ -1 +1 @@\n-old\n+${XSS}\n ctx`, {
        headers: { 'Content-Type': 'application/octet-stream' },
      }),
    );
    await create();
    await fixture.componentInstance.togglePatch('r1');
    fixture.detectChanges();
    const lines = [...el().querySelectorAll('hrm-patch-viewer .line')];
    expect(lines.map((l) => l.className.replace('line ', ''))).toEqual(['file', 'hunk', 'del', 'add', 'ctx']);
    expect(lines[3].textContent).toBe('+' + XSS);
    expect(el().querySelectorAll('script, img').length).toBe(0);
  });

  it('shows a 404 as "not found"', async () => {
    fake = new FakeApi();
    fake.on('GET', '/api/v1/work-requests/w1', () => problem(404, 'work_request.not_found', 'Not Found'));
    TestBed.configureTestingModule({ imports: [WorkRequestDetailPage], providers: [...fake.providers(), provideRouter([])] });
    fixture = TestBed.createComponent(WorkRequestDetailPage);
    fixture.componentRef.setInput('id', 'w1');
    fixture.detectChanges();
    await settle();
    fixture.detectChanges();
    expect(el().querySelector('[role="alert"]')?.textContent).toContain('Không tìm thấy yêu cầu');
  });
});

describe('safeHttpUrl', () => {
  it.each([
    ['https://github.com/o/r/pull/1', 'https://github.com/o/r/pull/1'],
    ['javascript:alert(1)', null],
    ['data:text/html,x', null],
    [null, null],
  ])('%s', (input, expected) => expect(safeHttpUrl(input)).toBe(expected));
});
