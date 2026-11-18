import { TestBed } from '@angular/core/testing';
import { HrmApiError } from '@hrm/api';
import { FakeApi, problem, settle } from '../../testing/fake-api';
import { ControlledSse } from '../../testing/sse-stream';
import { SessionService } from './session.service';
import { SseEvent } from './sse-parser';
import { SSE_RETRY_DELAY, SseService } from './sse.service';

describe('SseService', () => {
  let fake: FakeApi;
  let service: SseService;

  beforeEach(() => {
    fake = new FakeApi();
    TestBed.configureTestingModule({ providers: [...fake.providers(), { provide: SSE_RETRY_DELAY, useValue: () => 0 }] });
    TestBed.inject(SessionService).signIn('key-1');
    service = TestBed.inject(SseService);
  });

  it('streams events with the API key header and completes when the server closes the stream', async () => {
    const sse = new ControlledSse();
    fake.on('GET', '/api/v1/work-requests/w1/events', () => sse.response);
    const seen: SseEvent[] = [];
    let completed = false;
    service.stream('w1').subscribe({ next: (e) => seen.push(e), complete: () => (completed = true) });
    await settle();

    expect(fake.calls[0].headers.get('X-Api-Key')).toBe('key-1');
    expect(fake.calls[0].url.href).not.toContain('key-1');
    sse.event('status', { status: 'Running' });
    sse.send(': heartbeat\n\n');
    sse.event('status', { status: 'Completed' });
    await settle();
    expect(seen.map((e) => JSON.parse(e.data).status)).toEqual(['Running', 'Completed']);
    expect(completed).toBe(false);

    sse.close();
    await settle();
    expect(completed).toBe(true);
  });

  it('reconnects after a server error, then keeps streaming', async () => {
    const sse = new ControlledSse();
    let calls = 0;
    fake.on('GET', '/api/v1/work-requests/w1/events', () =>
      ++calls === 1 ? problem(503, 'server.unavailable', 'Unavailable') : sse.response,
    );
    const seen: string[] = [];
    service.stream('w1').subscribe((e) => seen.push(e.event));
    await settle(10);
    sse.event('review', { reviewRounds: [] });
    await settle();
    expect(calls).toBe(2);
    expect(seen).toEqual(['review']);
  });

  it('errors without retrying on 401', async () => {
    fake.on('GET', '/api/v1/work-requests/w1/events', () => problem(401, 'auth.invalid_key', 'Unauthorized'));
    let error: unknown;
    service.stream('w1').subscribe({ error: (e: unknown) => (error = e) });
    await settle(10);
    expect(error).toBeInstanceOf(HrmApiError);
    expect(fake.calls.length).toBe(1);
  });

  it('stops reading when unsubscribed', async () => {
    const sse = new ControlledSse();
    fake.on('GET', '/api/v1/work-requests/w1/events', () => sse.response);
    const seen: string[] = [];
    const sub = service.stream('w1').subscribe((e) => seen.push(e.event));
    await settle();
    sub.unsubscribe();
    sse.event('status', { status: 'Running' });
    await settle();
    expect(seen).toEqual([]);
  });
});
