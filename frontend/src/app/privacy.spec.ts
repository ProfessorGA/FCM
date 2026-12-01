import { HttpErrorResponse } from '@angular/common/http';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { Chat } from './chat';
import { Api, SessionStore } from './core';
import { DataRights } from './data-rights';
import { ErasureReview } from './erasure-review';
import { Realtime } from './realtime';

const time = '2026-11-27T12:00:00Z';
const pending = { id: 'case-one', status: 'pending', createdAt: time, updatedAt: time };

afterEach(() => {
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
});

describe('Main account data controls', () => {
  it('requires the typed confirmation and lets a pending request be cancelled', async () => {
    const api = { get: vi.fn().mockResolvedValue([]), post: vi.fn().mockResolvedValue(pending), delete: vi.fn().mockResolvedValue(undefined) };
    TestBed.configureTestingModule({ imports: [DataRights], providers: [{ provide: Api, useValue: api }] });
    const fixture = TestBed.createComponent(DataRights);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;
    const request = Array.from(root.querySelectorAll('button')).find(button => button.textContent === 'Request erasure');
    expect(request).toBeDefined();
    request?.click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const submit = root.querySelector<HTMLButtonElement>('button[type=submit]')!;
    expect(submit.disabled).toBe(true);
    const input = root.querySelector<HTMLInputElement>('[name=confirmation]')!;
    input.value = 'ERASE';
    input.dispatchEvent(new Event('input', { bubbles: true }));
    await fixture.whenStable();
    fixture.detectChanges();
    expect(submit.disabled).toBe(false);
    submit.click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(api.post).toHaveBeenCalledWith('/privacy/erasure-requests', { confirmation: 'ERASE' });
    expect(root.textContent).toContain('Pending review');
    api.get.mockResolvedValueOnce([{ ...pending, status: 'cancelled' }]);
    const cancel = Array.from(root.querySelectorAll('button')).find(button => button.textContent === 'Cancel request');
    expect(cancel).toBeDefined();
    cancel?.click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(api.delete).toHaveBeenCalledWith('/privacy/erasure-requests/case-one');
    expect(root.textContent).toContain('Cancelled');
  });

  it('downloads JSON on request and uses the returned cursor for older messages', async () => {
    const api = {
      get: vi.fn(async (path: string) => {
        if (path === '/privacy/erasure-requests') return [];
        return { generatedAt: time, messages: [{ id: 'message-one' }], nextCursor: path.includes('before') ? null : 'cursor&one' };
      }),
    };
    const createObjectURL = vi.fn(() => 'blob:export');
    const revokeObjectURL = vi.fn();
    vi.stubGlobal('URL', class extends URL {
      static override createObjectURL = createObjectURL;
      static override revokeObjectURL = revokeObjectURL;
    });
    const downloads: string[] = [];
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) {
      downloads.push(this.download);
    });
    TestBed.configureTestingModule({ imports: [DataRights], providers: [{ provide: Api, useValue: api }] });
    const fixture = TestBed.createComponent(DataRights);
    fixture.detectChanges();
    await fixture.componentInstance.exportData();
    await fixture.componentInstance.exportData(true);
    expect(api.get).toHaveBeenCalledWith('/privacy/export');
    expect(api.get).toHaveBeenCalledWith('/privacy/export?before=cursor%26one');
    expect(createObjectURL).toHaveBeenCalledTimes(2);
    expect(downloads).toEqual(['fcm-account-data-2026-11-27-001.json', 'fcm-account-data-2026-11-27-002.json']);
    expect(fixture.componentInstance.exportCursor()).toBeNull();
  });
});

describe('Super Admin erasure review', () => {
  it('requires a reason, and a held request can only be released', async () => {
    const item = { ...pending, status: 'held', username: 'river', userId: 'account-one' };
    const queue = { items: [item], nextCursor: null };
    const api = { get: vi.fn().mockResolvedValue(queue), post: vi.fn().mockResolvedValue(undefined) };
    TestBed.configureTestingModule({
      imports: [ErasureReview],
      providers: [provideRouter([]), { provide: Api, useValue: api }, { provide: SessionStore, useValue: {} }],
    });
    const fixture = TestBed.createComponent(ErasureReview);
    fixture.detectChanges();
    await fixture.whenStable();
    const screen = fixture.componentInstance;
    screen.open(screen.items()[0]);
    fixture.detectChanges();
    expect(Array.from(fixture.nativeElement.querySelectorAll('option'), (option: unknown) => (option as HTMLOptionElement).value))
      .toEqual(['', 'release']);
    await screen.decide();
    screen.reason = 'An audited reason for releasing the hold';
    screen.action = 'fulfill';
    await screen.decide();
    expect(api.post).not.toHaveBeenCalled();
    screen.action = 'release';
    await screen.decide();
    expect(api.post).toHaveBeenCalledWith('/super-admin/privacy/erasure-requests/case-one/decision',
      { action: 'release', reason: 'An audited reason for releasing the hold' });
  });
});

describe('trusted device chat history', () => {
  it('clears loaded messages after the server denies access and offers device recovery', async () => {
    const routeId = 'room-one';
    const params = convertToParamMap({ id: routeId });
    let trusted = true;
    let archived = false;
    const message = 'Private message previously loaded on this session';
    const api = {
      get: vi.fn(async (path: string) => {
        if (!trusted) throw new HttpErrorResponse({ status: 403 });
        if (path.endsWith('/messages')) {
          return { items: [{ id: 'm-one', senderId: 'peer', senderName: 'Peer', createdAt: time, body: message, reactions: [], isUnread: true }], nextCursor: null };
        }
        return [{ id: routeId, title: 'The group', kind: 'group', lastMessage: message, unreadCount: 0, archivedAt: archived ? time : null }];
      }),
      post: vi.fn().mockResolvedValue(undefined),
    };
    TestBed.configureTestingModule({
      imports: [Chat],
      providers: [
        provideRouter([]), { provide: Api, useValue: api },
        { provide: ActivatedRoute, useValue: { paramMap: of(params), snapshot: { data: {}, paramMap: params } } },
        { provide: SessionStore, useValue: { current: signal({ id: 'account-one', ownerId: 'account-one' }) } },
        { provide: Realtime, useValue: { syncWith: () => () => {}, event: signal(null), unreadChats: signal({ total: 1, direct: 0, group: 1 }), refreshUnreadChats: vi.fn().mockResolvedValue(undefined) } },
      ],
    });
    const fixture = TestBed.createComponent(Chat);
    fixture.detectChanges();
    await fixture.componentInstance.reload();
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain(message);
    expect(fixture.nativeElement.querySelector('.unread-divider')?.textContent).toContain('New messages');
    expect(fixture.nativeElement.querySelector('.new-message')?.textContent).toContain(message);
    expect(fixture.nativeElement.querySelector('#new-message')).not.toBeNull();
    archived = true;
    await fixture.componentInstance.reload();
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain(message);
    expect(fixture.nativeElement.textContent).toContain('Archived group · Read only');
    expect(fixture.nativeElement.querySelector('#new-message')).toBeNull();
    trusted = false;
    await fixture.componentInstance.reload();
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).not.toContain(message);
    expect(fixture.nativeElement.textContent).toContain('Verify this device to open chat history');
    expect(fixture.nativeElement.querySelector('a[href="/app/devices"]')).not.toBeNull();
  });
});
