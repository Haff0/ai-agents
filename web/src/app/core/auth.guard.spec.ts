import { TestBed } from '@angular/core/testing';
import { ActivatedRouteSnapshot, Router, RouterStateSnapshot, UrlTree, provideRouter } from '@angular/router';
import { authGuard, safeReturnUrl } from './auth.guard';
import { SessionService } from './session.service';

describe('authGuard', () => {
  const run = (url: string) =>
    TestBed.runInInjectionContext(() =>
      authGuard({} as ActivatedRouteSnapshot, { url } as RouterStateSnapshot),
    );

  beforeEach(() => TestBed.configureTestingModule({ providers: [provideRouter([])] }));

  it('redirects to /login with returnUrl when there is no key', () => {
    const result = run('/requests?status=Failed');
    expect(result).toBeInstanceOf(UrlTree);
    expect(TestBed.inject(Router).serializeUrl(result as UrlTree)).toBe(
      '/login?returnUrl=%2Frequests%3Fstatus%3DFailed',
    );
  });

  it('allows navigation after sign-in', () => {
    TestBed.inject(SessionService).signIn('key');
    expect(run('/requests')).toBe(true);
  });
});

describe('safeReturnUrl', () => {
  it.each([
    [null, '/requests'],
    ['', '/requests'],
    ['https://evil.example', '/requests'],
    ['//evil.example/x', '/requests'],
    ['/\\evil.example', '/requests'],
    ['/login?returnUrl=/x', '/requests'],
    ['/requests/abc?x=1', '/requests/abc?x=1'],
  ])('%s -> %s', (input, expected) => {
    expect(safeReturnUrl(input)).toBe(expected);
  });
});

describe('SessionService', () => {
  it('rejects an empty key and clears projects on sign-out', () => {
    const session = new SessionService();
    expect(() => session.signIn('   ')).toThrow();
    session.signIn('k');
    session.projects.set([{ id: 'p', name: 'P' }]);
    session.signOut();
    expect(session.signedIn()).toBe(false);
    expect(session.apiKey()).toBeNull();
    expect(session.projects()).toEqual([]);
  });
});
