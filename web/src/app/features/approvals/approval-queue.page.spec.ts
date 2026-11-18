import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { FakeApi, json, problem, settle } from '../../../testing/fake-api';
import { SessionService } from '../../core/session.service';
import { ApprovalQueuePage } from './approval-queue.page';

const HASH = 'a'.repeat(64);

describe('ApprovalQueuePage', () => {
  let fake: FakeApi;
  let fixture: ComponentFixture<ApprovalQueuePage>;
  const el = () => fixture.nativeElement as HTMLElement;

  async function create() {
    TestBed.configureTestingModule({ imports: [ApprovalQueuePage], providers: [...fake.providers(), provideRouter([])] });
    TestBed.inject(SessionService).signIn('key');
    fixture = TestBed.createComponent(ApprovalQueuePage);
    fixture.detectChanges();
    await settle(10);
    fixture.detectChanges();
  }

  beforeEach(() => {
    fake = new FakeApi()
      .on('GET', '/api/v1/work-requests', (call) =>
        call.url.searchParams.get('status') === 'AwaitingApproval'
          ? json({ items: [{ id: 'w1', title: 'Need plan approval', status: 'AwaitingApproval' }], nextCursor: null })
          : json({
              items: [
                { id: 'w2', title: 'Over budget', status: 'Failed', summary: 'BudgetExceeded: monthly cap 10 USD' },
                { id: 'w3', title: 'Plain failure', status: 'Failed', summary: 'Build failed' },
              ],
              nextCursor: null,
            }),
      )
      .on('GET', '/api/v1/work-requests/w1/approval', () =>
        json({ id: 'ap1', workRequestId: 'w1', stage: 'Plan', decision: 'Pending', reasons: 'protected path', snapshot: '<script>x</script> plan', snapshotHash: HASH, expiresUtc: '2026-10-24T08:00:00Z' }),
      );
  });

  it('lists plan/diff approvals and only budget-blocked failures', async () => {
    await create();
    expect(el().querySelector('#gate-h')?.textContent).toContain('(1)');
    expect(el().querySelector('#budget-h')?.textContent).toContain('(1)');
    expect(el().textContent).toContain('Over budget');
    expect(el().textContent).not.toContain('Plain failure');
    expect(el().querySelector('.snapshot')?.textContent).toBe('<script>x</script> plan');
    expect(el().querySelector('script')).toBeNull();
  });

  it('approves with the snapshot hash as expectedHash and removes the item', async () => {
    fake.on('POST', '/api/v1/work-requests/w1/approve', () => json({ id: 'ap1', decision: 'Approved' }));
    await create();
    const page = fixture.componentInstance;
    await page.decide(page.approvals()[0], true);
    fixture.detectChanges();
    const call = fake.calls.find((c) => c.method === 'POST')!;
    expect(call.body).toEqual({ expectedHash: HASH, reason: null });
    expect(page.approvals()).toEqual([]);
    expect(el().querySelector('[role="status"]')?.textContent).toContain('Đã duyệt');
  });

  it('requires a reason to reject and reports a stale snapshot (409)', async () => {
    fake.on('POST', '/api/v1/work-requests/w1/reject', () => problem(409, 'approval.stale', 'Snapshot changed'));
    await create();
    const page = fixture.componentInstance;
    await page.decide(page.approvals()[0], false);
    expect(fake.calls.some((c) => c.method === 'POST')).toBe(false);
    expect(page.message()).toContain('Cần nhập lý do');

    page.reasons['w1'] = 'Wrong scope';
    await page.decide(page.approvals()[0], false);
    expect(fake.calls.find((c) => c.method === 'POST')!.body).toEqual({ expectedHash: HASH, reason: 'Wrong scope' });
    expect(page.message()).toContain('đã thay đổi');
    expect(page.approvals().length).toBe(1);
  });

  it('approves a budget block and shows 403 when the caller is not the project owner', async () => {
    let allowed = false;
    fake.on('POST', '/api/v1/work-requests/w2/budget-approval', () =>
      allowed ? json({ id: 'w2', approvedBy: 'alice' }, 202) : problem(403, 'project.forbidden', 'Forbidden'),
    );
    await create();
    const page = fixture.componentInstance;
    await page.approveBudget(page.budget()[0]);
    expect(page.message()).toContain('không có quyền');
    allowed = true;
    page.reasons['w2'] = 'ok';
    await page.approveBudget(page.budget()[0]);
    expect(fake.calls.filter((c) => c.method === 'POST').at(-1)!.body).toEqual({ reason: 'ok' });
    expect(page.budget()).toEqual([]);
  });
});
