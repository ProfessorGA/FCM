import { HttpErrorResponse } from '@angular/common/http';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { describe, expect, it, vi } from 'vitest';
import { Api, SessionStore } from './core';
import { Games } from './games';
import { Pwa } from './pwa';
import { Realtime } from './realtime';

const id = 'f69fa174-18ee-475d-a6bb-e4efdf0a8692';
const room = {
  id, code: 'BCDF234', gameId: 'tic-tac-toe', status: 'playing', version: 4, solo: false, mySlot: 0,
  hostSlot: 0, turnSlot: 0, turnSeconds: 45, graceSeconds: 90, deadline: null, winnerSlots: [],
  updatedAt: '2026-11-27T14:00:00Z', resultReason: null, state: { board: Array(9).fill(null), scores: [0, 0] },
  players: [{ slot: 0, nickname: 'First', ready: true, forfeited: false, bot: false },
    { slot: 1, nickname: 'Second', ready: true, forfeited: false, bot: false }],
};

describe('Games room', () => {
  async function openRoom(post: ReturnType<typeof vi.fn>) {
    const parameters = convertToParamMap({ id });
    const definitions = [{ id: 'tic-tac-toe', title: 'Tic-Tac-Toe', minPlayers: 2, maxPlayers: 2,
      supportsSolo: true, rules: 'Line up three marks to win.' }];
    await TestBed.configureTestingModule({
      imports: [Games],
      providers: [
        provideRouter([]),
        { provide: ActivatedRoute, useValue: { paramMap: of(parameters), snapshot: { paramMap: parameters, data: {} } } },
        { provide: Api, useValue: { get: vi.fn(async (path: string) => path === '/games' ? definitions : room), post } },
        { provide: SessionStore, useValue: { current: signal({ mode: 'main' }) } },
        { provide: Realtime, useValue: { state: signal('connected'), event: signal(null), syncWith: () => () => {} } },
        { provide: Pwa, useValue: { unsubscribe: vi.fn() } },
      ],
    }).compileComponents();

    const fixture = TestBed.createComponent(Games);
    fixture.detectChanges();
    await fixture.componentInstance.refresh(true);
    await fixture.whenStable();
    fixture.detectChanges();
    return fixture;
  }

  it('submits the selected square and renders the authoritative board version', async () => {
    const board = [0, ...Array(8).fill(null)];
    const post = vi.fn().mockResolvedValue({ ...room, version: 5, turnSlot: 1, state: { ...room.state, board } });
    const fixture = await openRoom(post);
    const button = (fixture.nativeElement as HTMLElement).querySelector<HTMLButtonElement>('button[aria-label="Square 1, empty"]');
    expect(button?.disabled).toBe(false);
    button?.click();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(post).toHaveBeenCalledWith(
      '/rooms/' + id + '/moves', expect.objectContaining({ action: 'place', index: 0, version: 4, moveId: expect.any(String) }),
    );
    expect(fixture.nativeElement.querySelector('button[aria-label="Square 1, X"]')).not.toBeNull();
    expect(fixture.nativeElement.textContent).toContain('Second is playing');
    fixture.destroy();
  });

  it('retries a lost confirmation using the original operation ID and version', async () => {
    const post = vi.fn()
      .mockRejectedValueOnce(new HttpErrorResponse({ status: 503 }))
      .mockResolvedValueOnce({ ...room, version: 5, turnSlot: 1 });
    const fixture = await openRoom(post);
    (fixture.nativeElement as HTMLElement).querySelector<HTMLButtonElement>('button[aria-label="Square 1, empty"]')?.click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Retry this move');
    await fixture.componentInstance.retryMove();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(post).toHaveBeenCalledTimes(2);
    expect(post.mock.calls[0]).toEqual(post.mock.calls[1]);
    expect(fixture.nativeElement.textContent).not.toContain('Retry this move');
    fixture.destroy();
  });
});
