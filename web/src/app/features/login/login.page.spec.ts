import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, Router, convertToParamMap, provideRouter } from '@angular/router';
import { FakeApi, json, problem, settle } from '../../../testing/fake-api';
import { SessionService } from '../../core/session.service';
import { LoginPage } from './login.page';

describe('LoginPage', () => {
  let fake: FakeApi;

  function create(returnUrl: string | null = null) {
    TestBed.configureTestingModule({
      imports: [LoginPage],
      providers: [
        ...fake.providers(),
        provideRouter([]),
        { provide: ActivatedRoute, useValue: { snapshot: { queryParamMap: convertToParamMap(returnUrl ? { returnUrl } : {}) } } },
      ],
    });
    const fixture = TestBed.createComponent(LoginPage);
    fixture.detectChanges();
    return fixture;
  }

  beforeEach(() => (fake = new FakeApi()));

  it('shows the API error and forgets the key when it is rejected', async () => {
    fake.on('GET', '/api/v1/projects', () => problem(401, 'auth.invalid_key', 'Invalid API key'));
    const fixture = create();
    fixture.componentInstance.apiKey = 'wrong';
    await fixture.componentInstance.submit();
    fixture.detectChanges();

    expect(fake.calls[0].headers.get('X-Api-Key')).toBe('wrong');
    expect(TestBed.inject(SessionService).signedIn()).toBe(false);
    const alert = (fixture.nativeElement as HTMLElement).querySelector('[role="alert"]');
    expect(alert?.textContent).toContain('Invalid API key (HTTP 401');
  });

  it('keeps the key, loads projects and navigates to a safe returnUrl on success', async () => {
    fake.on('GET', '/api/v1/projects', () => json({ items: [{ id: 'p1', name: 'Default' }], nextCursor: null }));
    const fixture = create('/requests?status=Failed');
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigateByUrl').mockResolvedValue(true);
    fixture.componentInstance.apiKey = 'good';
    await fixture.componentInstance.submit();
    await settle();

    const session = TestBed.inject(SessionService);
    expect(session.apiKey()).toBe('good');
    expect(session.projects().map((p) => p.name)).toEqual(['Default']);
    expect(navigate).toHaveBeenCalledWith('/requests?status=Failed');
    expect(fixture.componentInstance.apiKey).toBe('');
  });

  it('never navigates to an external returnUrl', async () => {
    fake.on('GET', '/api/v1/projects', () => json({ items: [], nextCursor: null }));
    const fixture = create('https://evil.example/');
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigateByUrl').mockResolvedValue(true);
    fixture.componentInstance.apiKey = 'good';
    await fixture.componentInstance.submit();
    expect(navigate).toHaveBeenCalledWith('/requests');
  });

  it('renders the key input as a password field', () => {
    const input = (create().nativeElement as HTMLElement).querySelector('input');
    expect(input?.getAttribute('type')).toBe('password');
    expect(input?.getAttribute('autocomplete')).toBe('off');
  });
});
