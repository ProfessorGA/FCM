import { HttpErrorResponse } from '@angular/common/http';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, NavigationEnd, provideRouter, Router } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { filter, firstValueFrom, of } from 'rxjs';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { Admin } from './admin';
import { routes } from './app';
import { Api, Session, SessionStore } from './core';
import { Pwa } from './pwa';
import { Realtime } from './realtime';

describe('Admin profile password changes', () => {
  afterEach(() => vi.unstubAllGlobals());

  it.each([
    ['admin', '/admin/profile', 'section-admin'],
    ['super', '/super-admin/profile', 'section-superadmin'],
  ] as const)('validates the %s form and returns to sign-in after server revocation', async (mode, path, autofill) => {
    vi.stubGlobal('matchMedia', vi.fn(() => ({ matches: false, addEventListener: vi.fn(), removeEventListener: vi.fn() })));
    const active: Session = {
      id: 'fixture-account', sessionId: 'fixture-session', ownerId: 'fixture-account', username: 'operator',
      displayName: 'Operator', mode, permissions: [], status: 'approved', serverTime: new Date().toISOString(),
      expiresAt: new Date(Date.now() + 600_000).toISOString(),
    };
    let finishChange!: () => void;
    const wrongPassword = 'The current password is incorrect. Try again.';
    const post = vi.fn()
      .mockRejectedValueOnce(new HttpErrorResponse({ status: 400, error: { title: wrongPassword } }))
      .mockImplementationOnce(() => new Promise<void>(resolve => { finishChange = resolve; }));
    TestBed.configureTestingModule({
      providers: [
        provideRouter(routes),
        { provide: Api, useValue: { get: vi.fn().mockResolvedValue(active), post } },
        { provide: Pwa, useValue: {} },
        { provide: Realtime, useValue: { state: signal('connected'), event: signal(null), syncWith: () => () => {} } },
      ],
    });
    const harness = await RouterTestingHarness.create(path);
    await harness.fixture.whenStable();
    const root = harness.routeNativeElement!;
    const field = (name: string) => root.querySelector<HTMLInputElement>(`input[name=${name}]`)!;
    const submit = root.querySelector<HTMLButtonElement>('button[type=submit]')!;
    const enter = (name: string, value: string) => {
      const input = field(name);
      input.value = value;
      input.dispatchEvent(new Event('input', { bubbles: true }));
      harness.detectChanges();
    };
    const fill = (currentPassword: string, newPassword: string, confirmation: string) => {
      enter('currentPassword', currentPassword);
      enter('newPassword', newPassword);
      enter('confirmPassword', confirmation);
    };

    expect(root.querySelector(`a[href="${path}"]`)?.textContent).toContain('Profile & security');
    expect(field('currentPassword').autocomplete).toBe(`${autofill} current-password`);
    expect(field('newPassword').autocomplete).toBe(`${autofill} new-password`);
    const currentPassword = 'fixture current password';
    const newPassword = '  fixture replacement password  ';
    fill('', newPassword, newPassword);
    expect(submit.disabled).toBe(true);
    enter('currentPassword', currentPassword);
    enter('newPassword', 'short');
    expect(submit.disabled).toBe(true);
    enter('newPassword', 'x'.repeat(129));
    expect(submit.disabled).toBe(true);
    fill(currentPassword, newPassword, 'a different confirmation');
    submit.click();
    harness.detectChanges();
    expect(root.textContent).toContain('The new passwords must match.');
    expect(post).not.toHaveBeenCalled();

    fill('fixture wrong password', newPassword, newPassword);
    submit.click();
    await harness.fixture.whenStable();
    harness.detectChanges();
    expect(root.textContent).toContain(wrongPassword);
    expect(['currentPassword', 'newPassword', 'confirmPassword'].map(name => field(name).value)).toEqual(['', '', '']);

    const router = TestBed.inject(Router);
    const signIn = firstValueFrom(router.events.pipe(filter(event => event instanceof NavigationEnd && event.urlAfterRedirects === '/admin/login')));
    fill(currentPassword, newPassword, newPassword);
    submit.click();
    const store = TestBed.inject(SessionStore);
    store.expire();
    expect(store.current()).toBe(active);
    finishChange();
    await signIn;
    harness.detectChanges();
    expect(store.current()).toBeNull();
    expect(store.unauthorized()).toBe(false);
    expect(post).toHaveBeenCalledTimes(2);
    expect(post).toHaveBeenLastCalledWith('/admin/password', { currentPassword, newPassword });
    expect(harness.routeNativeElement?.textContent).toContain('Password changed. Sign in to continue.');
    expect(harness.routeNativeElement?.textContent).not.toContain('Your session ended.');
  });
});

describe('Super Admin elevation', () => {
  it('blocks an invalid code and submits a valid code with its leading zero', async () => {
    const elevate = vi.fn().mockRejectedValueOnce(new HttpErrorResponse({ status: 401 })).mockResolvedValue(undefined);
    const refresh = vi.fn().mockResolvedValue({ mode: 'admin' });
    TestBed.configureTestingModule({
      imports: [Admin],
      providers: [
        provideRouter([]), { provide: Api, useValue: {} },
        { provide: ActivatedRoute, useValue: { snapshot: { data: { page: 'elevate' }, paramMap: convertToParamMap({}) } } },
        { provide: SessionStore, useValue: { current: signal({ mode: 'admin' }), elevate, refresh } },
        { provide: Realtime, useValue: { syncWith: () => () => {}, event: signal(null) } },
      ],
    });
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigateByUrl').mockResolvedValue(true);
    const fixture = TestBed.createComponent(Admin);
    fixture.detectChanges();
    await fixture.whenStable();
    const screen = fixture.componentInstance;
    const examplePassword = 'example-for-this-test-only';
    screen.username = 'Example-super';
    screen.password = examplePassword;
    fixture.detectChanges();
    await fixture.whenStable();

    const root = fixture.nativeElement as HTMLElement;
    const code = root.querySelector<HTMLInputElement>('input[name=superAdminCode]')!;
    const submit = root.querySelector<HTMLButtonElement>('button[type=submit]')!;
    expect(code.getAttribute('aria-describedby')).toBe('elevation-code-hint');
    expect(root.textContent).toContain('Include any leading zero.');

    code.value = '1234567';
    code.dispatchEvent(new Event('input', { bubbles: true }));
    code.dispatchEvent(new Event('blur'));
    fixture.detectChanges();
    expect(submit.disabled).toBe(true);
    expect(code.getAttribute('aria-invalid')).toBe('true');
    await screen.elevate();
    expect(elevate).not.toHaveBeenCalled();

    code.value = '012345';
    code.dispatchEvent(new Event('input', { bubbles: true }));
    fixture.detectChanges();
    expect(submit.disabled).toBe(false);
    submit.click();
    await fixture.whenStable();
    expect(elevate).toHaveBeenCalledWith('Example-super', examplePassword, '012345');
    expect(refresh).toHaveBeenCalledOnce();
    expect(root.textContent).toContain('try a fresh code from the authenticator entry for this site');
    expect(navigate).not.toHaveBeenCalled();
    screen.password = examplePassword;
    screen.mfaCode = '023456';
    await screen.elevate();
    expect(elevate).toHaveBeenLastCalledWith('Example-super', examplePassword, '023456');
    expect(navigate).toHaveBeenCalledWith('/super-admin', { replaceUrl: true });
  });
});

describe('Manual account approval', () => {
  it('loads a single user’s contact details on demand and approves that version', async () => {
    const user = {
      id: 'pending-user', username: 'river', displayName: 'River', status: 'pending',
      emailVerifiedAt: null, contactSubmittedAt: '2026-12-01T00:00:00Z',
    };
    const details = {
      fullName: 'River Example', email: 'river@example.test', phone: '+1 555 010 0200',
      submittedAt: user.contactSubmittedAt, reviewVersion: 'review-version',
    };
    let approved = false;
    const get = vi.fn(async (path: string) => path.endsWith('/contact-review') ? details : {
      items: [approved ? { ...user, status: 'approved' } : user], nextCursor: null,
    });
    const patch = vi.fn(async () => { approved = true; });
    TestBed.configureTestingModule({
      imports: [Admin],
      providers: [
        provideRouter([]), { provide: Api, useValue: { get, patch } },
        { provide: ActivatedRoute, useValue: { snapshot: { data: { page: 'users' }, paramMap: convertToParamMap({}) } } },
        { provide: SessionStore, useValue: { current: signal({ mode: 'admin', permissions: ['verification.manage'] }) } },
        { provide: Realtime, useValue: { syncWith: () => () => {}, event: signal(null) } },
      ],
    });
    const fixture = TestBed.createComponent(Admin);
    await fixture.componentInstance.load();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;
    const button = (label: string) => Array.from(root.querySelectorAll('button')).find(item => item.textContent?.trim() === label)!;
    expect(root.textContent).not.toContain(details.email);
    expect(get.mock.calls.every(([path]) => path === '/admin/users')).toBe(true);

    button('Approve').click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(get).toHaveBeenLastCalledWith('/admin/users/pending-user/contact-review');
    expect(root.textContent).toContain(details.email);
    expect(root.textContent).toContain(details.phone);

    button('Approve account').click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(patch).toHaveBeenCalledWith('/admin/users/pending-user', { status: 'approved', reviewVersion: 'review-version' });
    expect(root.textContent).toContain('Account approved.');
    expect(root.textContent).not.toContain(details.email);
  });
});

describe('Super Admin account directory', () => {
  it('provisions explicit grants and sends only a supplied replacement password', async () => {
    const account = {
      id: 'admin-account', username: 'operator', status: 'approved', createdAt: '2026-11-27T12:00:00Z',
      maySuspend: true, mayRevokeSessions: false,
    };
    const api = {
      get: vi.fn().mockResolvedValue({ items: [], nextCursor: null }),
      post: vi.fn().mockResolvedValue(account),
      patch: vi.fn().mockResolvedValue({ ...account, status: 'suspended', maySuspend: false, mayRevokeSessions: true }),
    };
    TestBed.configureTestingModule({
      imports: [Admin],
      providers: [
        provideRouter([]), { provide: Api, useValue: api },
        { provide: ActivatedRoute, useValue: { snapshot: { data: { page: 'admins' }, paramMap: convertToParamMap({}) } } },
        { provide: SessionStore, useValue: { current: signal({ mode: 'super' }) } },
        { provide: Realtime, useValue: { syncWith: () => () => {}, event: signal(null) } },
      ],
    });
    const fixture = TestBed.createComponent(Admin);
    fixture.detectChanges();
    await fixture.whenStable();
    const screen = fixture.componentInstance;
    const exampleCredential = 'example-for-this-test-only';
    screen.openAdminForm();
    screen.adminUsername = 'operator';
    screen.adminPassword = exampleCredential;
    screen.adminMaySuspend = true;
    await screen.saveAdmin();
    fixture.detectChanges();
    expect(api.post).toHaveBeenCalledWith('/super-admin/admins', {
      username: 'operator', password: exampleCredential, maySuspend: true, mayRevokeSessions: false, mayGrantCoins: false, mayRecoverPasswords: false,
    });
    expect(screen.adminPassword).toBe('');
    expect(fixture.nativeElement.textContent).toContain('Suspend users');
    screen.openAdminForm(screen.adminAccounts()[0]);
    screen.adminActive = false;
    screen.adminMaySuspend = false;
    screen.adminMayRevoke = true;
    await screen.saveAdmin();
    fixture.detectChanges();
    expect(api.patch).toHaveBeenCalledWith('/super-admin/admins/admin-account', {
      active: false, maySuspend: false, mayRevokeSessions: true, mayGrantCoins: false, mayRecoverPasswords: false, password: undefined,
    });
    expect(fixture.nativeElement.textContent).toContain('Disabled');
    expect(fixture.nativeElement.textContent).toContain('Revoke sessions');
  });
});

describe('Super Admin live investigation', () => {
  it('follows only the active Activity tab and leaves the subscription on exit', async () => {
    const params = convertToParamMap({ id: 'target-account' });
    const stop = vi.fn();
    const watch = vi.fn().mockReturnValue(stop);
    const api = {
      get: vi.fn().mockResolvedValue({ user: { id: 'target-account', displayName: 'Target', username: 'target', status: 'approved' }, items: [] }),
    };
    TestBed.configureTestingModule({
      imports: [Admin],
      providers: [
        provideRouter([]), { provide: Api, useValue: api },
        { provide: ActivatedRoute, useValue: { paramMap: of(params), snapshot: { data: { page: 'investigation' }, paramMap: params } } },
        { provide: SessionStore, useValue: { current: signal({ mode: 'super' }) } },
        { provide: Realtime, useValue: { watch, syncWith: () => () => {}, event: signal(null) } },
      ],
    });
    const fixture = TestBed.createComponent(Admin);
    fixture.detectChanges();
    await fixture.whenStable();
    expect(watch).not.toHaveBeenCalled();
    await fixture.componentInstance.openTab('activity');
    fixture.detectChanges();
    expect(watch).toHaveBeenCalledOnce();
    expect(watch).toHaveBeenCalledWith('Investigation', 'target-account');
    await fixture.componentInstance.openTab('security');
    fixture.detectChanges();
    expect(stop).toHaveBeenCalledOnce();
    expect(watch).toHaveBeenCalledOnce();
  });
});
