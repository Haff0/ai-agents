import { TestBed } from '@angular/core/testing';
import { HrmApiError } from '@hrm/api';
import { FakeApi, json, problem } from '../../testing/fake-api';
import { ApiService } from './api.service';
import { describeError } from './api-error';
import { SessionService } from './session.service';

describe('ApiService', () => {
  let fake: FakeApi;
  let api: ApiService;
  let session: SessionService;

  beforeEach(() => {
    fake = new FakeApi().on('GET', '/api/v1/work-requests', () => json({ items: [], nextCursor: null }));
    TestBed.configureTestingModule({ providers: fake.providers() });
    api = TestBed.inject(ApiService);
    session = TestBed.inject(SessionService);
  });

  it('sends the in-memory API key only after sign-in', async () => {
    await expect(api.request('GET /api/v1/work-requests', { path: {} })).resolves.toBeTruthy();
    expect(fake.calls[0].headers.has('X-Api-Key')).toBe(false);

    session.signIn('  secret-key  ');
    await api.request('GET /api/v1/work-requests', { path: {}, query: { limit: 5, status: 'Running' } });
    const call = fake.calls[1];
    expect(call.headers.get('X-Api-Key')).toBe('secret-key');
    expect(call.url.searchParams.get('limit')).toBe('5');
    expect(call.url.searchParams.get('status')).toBe('Running');
    expect(call.url.href).not.toContain('secret-key');
  });

  it('passes explicit headers such as X-Project-Id and stops sending the key after sign-out', async () => {
    session.signIn('k1');
    await api.request('GET /api/v1/work-requests', { path: {}, headers: { 'X-Project-Id': 'p-1' } });
    expect(fake.calls[0].headers.get('X-Project-Id')).toBe('p-1');

    session.signOut();
    await api.request('GET /api/v1/work-requests', { path: {} });
    expect(fake.calls[1].headers.has('X-Api-Key')).toBe(false);
  });

  it('maps problem+json into HrmApiError with a display message', async () => {
    fake.on('GET', '/api/v1/work-requests', () => problem(401, 'auth.invalid_key', 'Unauthorized'));
    session.signIn('bad');
    const error = await api.request('GET /api/v1/work-requests', { path: {} }).catch((e: unknown) => e);
    expect(error).toBeInstanceOf(HrmApiError);
    expect(describeError(error)).toBe('Unauthorized (HTTP 401, auth.invalid_key, trace trace-1)');
  });

  it('describes a network failure without leaking details', () => {
    expect(describeError(new TypeError('Failed to fetch'))).toContain('Không gọi được API');
  });
});
