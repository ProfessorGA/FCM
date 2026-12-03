import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter, Router } from '@angular/router';
import { describe, expect, it, vi } from 'vitest';
import { Api, SessionStore } from './core';
import { SupportPortal } from './support-portal';

const time = '2026-12-02T00:00:00Z';
const id = '00000000-0000-4000-8000-000000000011';
const ticket = {
  id, subject: 'Approval appeal', category: 'account', priority: 'normal', status: 'open',
  createdAt: time, updatedAt: time, resolvedAt: null, unread: false, version: id,
};

describe('Support portal', () => {
  it('shows approval appeals to a limited account and opens a newly created ticket', async () => {
    const get = vi.fn(async (path: string) => path === '/support/tickets' ? { items: [], nextCursor: null } :
      { ticket, messages: [{ id, fromStaff: false, body: 'I need help with approval.', createdAt: time }], nextCursor: null });
    const post = vi.fn().mockResolvedValue(ticket);
    TestBed.configureTestingModule({ imports: [SupportPortal], providers: [
      provideRouter([]),
      { provide: Api, useValue: { get, post } },
      { provide: SessionStore, useValue: { current: signal({ mode: 'limited' }) } },
      { provide: ActivatedRoute, useValue: { snapshot: { data: {}, queryParamMap: convertToParamMap({}) } } },
    ] });
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    const fixture = TestBed.createComponent(SupportPortal);
    await fixture.whenStable();
    const portal = fixture.componentInstance;
    expect(portal.canRead()).toBe(true);
    portal.draft.subject = ticket.subject;
    portal.draft.body = 'I need help with approval.';
    await portal.create();
    fixture.detectChanges();

    expect(post).toHaveBeenCalledWith('/support/tickets', expect.objectContaining({
      category: 'account', priority: 'normal', subject: ticket.subject, clientOperationId: expect.any(String),
    }));
    expect(navigate).toHaveBeenCalledWith([], expect.objectContaining({ queryParams: { ticket: id } }));
    expect((fixture.nativeElement as HTMLElement).textContent).toContain('I need help with approval.');
  });

  it('shows a normal administrator the queue without requesting private ticket text', async () => {
    const get = vi.fn(async (path: string) => path.endsWith('/metrics')
      ? { since: time, counts: [{ status: 'open', count: 1 }], meanResponseMinutes: null, meanRating: null }
      : { items: [{ ...ticket, subject: null }], nextCursor: null });
    const post = vi.fn();
    TestBed.configureTestingModule({ imports: [SupportPortal], providers: [
      provideRouter([]),
      { provide: Api, useValue: { get, post } },
      { provide: SessionStore, useValue: { current: signal({ mode: 'admin' }) } },
      { provide: ActivatedRoute, useValue: { snapshot: {
        data: { staff: true }, queryParamMap: convertToParamMap({ ticket: id }),
      } } },
    ] });
    const fixture = TestBed.createComponent(SupportPortal);
    await fixture.whenStable();
    fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;
    expect(root.textContent).toContain('Last 30 days');
    expect(root.textContent).toContain('Elevate access to read ticket messages');
    expect(root.textContent).not.toContain(ticket.subject);
    expect(post).not.toHaveBeenCalled();
  });
});
