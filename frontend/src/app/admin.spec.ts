import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { describe, expect, it, vi } from 'vitest';
import { Admin } from './admin';
import { Api, SessionStore } from './core';
import { Realtime } from './realtime';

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
      username: 'operator', password: exampleCredential, maySuspend: true, mayRevokeSessions: false,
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
      active: false, maySuspend: false, mayRevokeSessions: true, password: undefined,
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
