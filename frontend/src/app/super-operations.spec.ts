import { TestBed } from '@angular/core/testing';
import { describe, expect, it, vi } from 'vitest';
import { Api } from './core';
import { GroupModeration, PlatformSettings } from './super-operations';

describe('Super Admin group moderation', () => {
  it('records an archive decision and keeps the group visible in the directory', async () => {
    const group = { id: 'group-one', title: 'Friends', memberCount: 2, createdAt: '2026-11-27T10:00:00Z', archivedAt: null, retentionHours: 24 };
    const api = {
      get: vi.fn(async (path: string) => path.endsWith('/members') ? [] : { items: [group], nextCursor: null }),
      post: vi.fn().mockResolvedValue(undefined),
    };
    TestBed.configureTestingModule({ imports: [GroupModeration], providers: [{ provide: Api, useValue: api }] });
    const fixture = TestBed.createComponent(GroupModeration);
    fixture.detectChanges();
    await fixture.whenStable();
    const screen = fixture.componentInstance;
    await screen.open(screen.groups()[0]);
    screen.groupAction = 'archive';
    await screen.decideGroup();
    expect(api.post).not.toHaveBeenCalled();
    screen.reason = '  Archive requested by moderators  ';
    await screen.decideGroup();
    fixture.detectChanges();
    expect(api.post).toHaveBeenCalledWith('/super-admin/groups/group-one/decision', {
      action: 'archive', reason: 'Archive requested by moderators', retentionHours: undefined,
    });
    expect(screen.groups()[0].archived).toBe(true);
    expect(fixture.nativeElement.textContent).toContain('Restore group');
  });
});

describe('Super Admin platform settings', () => {
  it('bounds temporary retention and saves the audited defaults', async () => {
    const api = {
      get: vi.fn().mockResolvedValue({ defaultGroupRetentionHours: null, guestAnalyticsEnabled: true, updatedAt: null }),
      put: vi.fn().mockResolvedValue({ defaultGroupRetentionHours: 24, guestAnalyticsEnabled: false, updatedAt: '2026-11-27T10:00:00Z' }),
    };
    TestBed.configureTestingModule({ imports: [PlatformSettings], providers: [{ provide: Api, useValue: api }] });
    const fixture = TestBed.createComponent(PlatformSettings);
    fixture.detectChanges();
    await fixture.whenStable();
    const screen = fixture.componentInstance;
    screen.temporary = true;
    screen.retention = 169;
    screen.guestAnalytics = false;
    screen.reason = 'Set a temporary default after review';
    await screen.save();
    expect(api.put).not.toHaveBeenCalled();
    screen.retention = 24;
    await screen.save();
    fixture.detectChanges();
    expect(api.put).toHaveBeenCalledWith('/super-admin/settings', {
      defaultGroupRetentionHours: 24, guestAnalyticsEnabled: false, chatUploadsPaused: false, reason: 'Set a temporary default after review',
    });
    expect(fixture.nativeElement.textContent).toContain('Platform settings saved');
  });
});
