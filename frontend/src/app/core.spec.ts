import { TestBed } from '@angular/core/testing';
import { ActivatedRouteSnapshot, provideRouter, Router, RouterStateSnapshot, UrlTree } from '@angular/router';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { Api, homeFor, query, requireMode, Session, SessionStore } from './core';
import { analyticsPage } from './analytics';

describe('account appearance and route isolation', () => {
  let favicon: HTMLLinkElement;
  let mode: Session['mode'];
  const serverClock = Date.now() - 30_000;
  const get = vi.fn();
  const post = vi.fn();

  function session(): Session {
    return {
      id: 'session-one', ownerId: 'owner-one', username: 'river', displayName: 'River', mode,
      expiresAt: new Date(serverClock + 60_000).toISOString(),
      serverTime: new Date(serverClock).toISOString(), status: 'approved', permissions: [],
    };
  }

  beforeEach(() => {
    vi.useFakeTimers();
    vi.stubGlobal('matchMedia', vi.fn(() => ({ matches: false, addEventListener: vi.fn(), removeEventListener: vi.fn() })));
    vi.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue({
      fillRect: vi.fn(), fillText: vi.fn(),
    } as unknown as CanvasRenderingContext2D);
    vi.spyOn(HTMLCanvasElement.prototype, 'toDataURL').mockReturnValue('data:image/png;base64,dGVzdA==');
    favicon = document.createElement('link');
    favicon.rel = 'icon';
    favicon.href = '/favicon.ico';
    document.head.append(favicon);
    mode = 'main';
    get.mockClear();
    post.mockClear();
    get.mockImplementation((path: string) => Promise.resolve(path === '/auth/session' ? session() : {
      theme: 'light', compact: true, tabTitle: 'My club', tabIcon: 'moon', notificationPreviews: false,
    }));
    post.mockImplementation((path: string) => Promise.resolve(path === '/auth/logout' ? undefined : session()));
    TestBed.configureTestingModule({ providers: [provideRouter([]), { provide: Api, useValue: { get, post } }] });
    vi.spyOn(TestBed.inject(Router), 'navigateByUrl').mockResolvedValue(true);
  });

  afterEach(() => {
    favicon.remove();
    sessionStorage.clear();
    delete document.documentElement.dataset['theme'];
    delete document.documentElement.dataset['density'];
    vi.restoreAllMocks();
    vi.unstubAllGlobals();
    vi.clearAllTimers();
    vi.useRealTimers();
  });

  it('loads server appearance at sign-in and clears account-specific browser state on logout', async () => {
    const store = TestBed.inject(SessionStore);
    await store.login('river', 'password', 60, false);
    expect(get).toHaveBeenCalledWith('/preferences');
    expect(document.title).toBe('My club');
    expect(favicon.getAttribute('href')).toMatch(/^data:image\/png/);
    expect(document.documentElement.dataset['theme']).toBe('light');
    sessionStorage.setItem('fcm:room-resume', 'old-ticket');
    await store.logout();
    expect(store.current()).toBeNull();
    expect(document.title).toBe('FCM · Your friends, together.');
    expect(favicon.getAttribute('href')).toBe('/favicon.ico');
    expect(document.documentElement.dataset['density']).toBe('comfortable');
    expect(sessionStorage.getItem('fcm:room-resume')).toBeNull();
  });

  it('isolates a Demo session from Main and Admin routes based on the server mode', async () => {
    mode = 'demo';
    const route = {} as ActivatedRouteSnapshot;
    const state = { url: '/app/chats' } as RouterStateSnapshot;
    const result = await TestBed.runInInjectionContext(() => requireMode('main')(route, state));
    expect(result instanceof UrlTree).toBe(true);
    expect(result?.toString()).toBe('/demo');
    expect(get).not.toHaveBeenCalledWith('/preferences');
    expect(await TestBed.runInInjectionContext(() => requireMode('main', 'demo')(route, state))).toBe(true);
  });

  it('keeps erasure review restricted to an elevated session', async () => {
    mode = 'admin';
    const route = {} as ActivatedRouteSnapshot;
    const state = { url: '/super-admin/privacy-requests' } as RouterStateSnapshot;
    const result = await TestBed.runInInjectionContext(() => requireMode('super')(route, state));
    expect(result?.toString()).toBe('/admin');
  });

  it('preserves a room resume ticket when server revocation precedes the sign-out response', async () => {
    const store = TestBed.inject(SessionStore);
    await store.ensure();
    sessionStorage.setItem('fcm:room-resume', 'one-time-ticket');
    let finishLogout!: () => void;
    post.mockImplementationOnce(() => new Promise<void>(resolve => { finishLogout = resolve; }));
    const leaving = store.logout({ preserveResume: true, to: '/login' });
    store.expire();
    expect(store.current()).not.toBeNull();
    finishLogout();
    await leaving;
    expect(store.current()).toBeNull();
    expect(sessionStorage.getItem('fcm:room-resume')).toBe('one-time-ticket');
  });

  it('uses server time to expire a session affected by client clock skew', async () => {
    const store = TestBed.inject(SessionStore);
    await store.ensure();
    expect(store.milliseconds()).toBeGreaterThan(59_000);
    vi.advanceTimersByTime(61_000);
    expect(store.current()).toBeNull();
    expect(store.unauthorized()).toBe(true);
  });
});

describe('public API routing helpers', () => {
  it('encodes user-supplied terms and skips empty optional parameters', () => {
    expect(query({ q: 'on/off & yes', before: null, after: 0 })).toBe('?q=on%2Foff+%26+yes&after=0');
    expect(query({ q: '', before: undefined })).toBe('');
  });
  it('routes each role to its own workspace', () => {
    expect(['main', 'demo', 'admin', 'super'].map(mode => homeFor(mode as Session['mode'])))
      .toEqual(['/app', '/demo', '/admin', '/super-admin']);
  });
  it('emits only coarse eligible areas and strips room IDs and query data', () => {
    expect(analyticsPage('/app/chats/private-id?q=secret#message', true)).toBe('chat');
    expect(analyticsPage('/register?invite=secret', false)).toBe('register');
    expect(analyticsPage('/verify?token=secret', false)).toBeUndefined();
    expect(analyticsPage('/demo/games/private-id', false)).toBeUndefined();
  });
});
