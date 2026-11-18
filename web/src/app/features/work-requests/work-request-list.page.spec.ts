import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { FakeApi, json, problem, settle } from '../../../testing/fake-api';
import { SessionService } from '../../core/session.service';
import { WorkRequestListPage } from './work-request-list.page';

const item = (id: string, title: string, extra: object = {}) => ({
  id,
  title,
  status: 'Running',
  updatedUtc: '2026-10-23T08:00:00Z',
  ...extra,
});

describe('WorkRequestListPage', () => {
  let fake: FakeApi;

  async function create() {
    TestBed.configureTestingModule({ imports: [WorkRequestListPage], providers: [...fake.providers(), provideRouter([])] });
    const session = TestBed.inject(SessionService);
    session.signIn('key');
    session.projects.set([{ id: 'p1', name: 'Alpha' }]);
    const fixture = TestBed.createComponent(WorkRequestListPage);
    fixture.detectChanges();
    await settle();
    fixture.detectChanges();
    return fixture;
  }

  beforeEach(() => (fake = new FakeApi()));

  it('lists requests and renders AI-generated text as plain text', async () => {
    fake.on('GET', '/api/v1/work-requests', () =>
      json({
        items: [item('a', 'Fix login', { summary: '<script>alert(1)</script><img src=x onerror=alert(2)>' })],
        nextCursor: null,
      }),
    );
    const el = (await create()).nativeElement as HTMLElement;

    expect(el.querySelector('.title')?.textContent).toContain('Fix login');
    expect(el.querySelector('.title')?.getAttribute('href')).toBe('/requests/a');
    expect(el.querySelector('.summary')?.textContent).toBe('<script>alert(1)</script><img src=x onerror=alert(2)>');
    expect(el.querySelector('script')).toBeNull();
    expect(el.querySelector('img')).toBeNull();
    expect(el.querySelector('hrm-status-badge')?.textContent).toContain('Running');
  });

  it('pages forward with the server cursor and back to the first page', async () => {
    fake.on('GET', '/api/v1/work-requests', (call) =>
      call.url.searchParams.get('cursor') === 'c2'
        ? json({ items: [item('b', 'Second page')], nextCursor: null })
        : json({ items: [item('a', 'First page')], nextCursor: 'c2' }),
    );
    const fixture = await create();
    const page = fixture.componentInstance;

    page.next();
    await settle();
    expect(fake.calls[1].url.searchParams.get('cursor')).toBe('c2');
    expect(page.items()[0].title).toBe('Second page');
    expect(page.pageIndex()).toBe(1);
    expect(page.nextCursor()).toBeNull();

    page.previous();
    await settle();
    expect(fake.calls[2].url.searchParams.has('cursor')).toBe(false);
    expect(page.items()[0].title).toBe('First page');
  });

  it('applies the status filter and sends X-Project-Id only when a project is chosen', async () => {
    fake.on('GET', '/api/v1/work-requests', () => json({ items: [], nextCursor: null }));
    const fixture = await create();
    expect(fake.calls[0].headers.has('X-Project-Id')).toBe(false);
    expect(fake.calls[0].url.searchParams.get('limit')).toBe('20');

    fixture.componentInstance.status = 'Failed';
    fixture.componentInstance.projectId = 'p1';
    fixture.componentInstance.reload();
    await settle();
    expect(fake.calls[1].url.searchParams.get('status')).toBe('Failed');
    expect(fake.calls[1].headers.get('X-Project-Id')).toBe('p1');
    fixture.detectChanges();
    expect((fixture.nativeElement as HTMLElement).querySelector('.empty')?.textContent).toContain('Không có yêu cầu');
  });

  it('shows the API error', async () => {
    fake.on('GET', '/api/v1/work-requests', () => problem(403, 'project.forbidden', 'Forbidden'));
    const el = (await create()).nativeElement as HTMLElement;
    expect(el.querySelector('[role="alert"]')?.textContent).toContain('Forbidden (HTTP 403, project.forbidden');
  });
});
