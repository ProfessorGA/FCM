import { computed, DestroyRef, effect, inject, Injectable, signal, untracked } from '@angular/core';
import { Api, SessionStore } from './core';
import { Realtime } from './realtime';

interface Balance { balance: number; unlimited: boolean }

@Injectable({ providedIn: 'root' })
export class WalletBalance {
  private readonly api = inject(Api);
  private readonly session = inject(SessionStore);
  private readonly realtime = inject(Realtime);
  private readonly key = computed(() => {
    const active = this.session.current();
    return active?.mode === 'main' || active?.mode === 'demo' ? active.sessionId ?? active.id : '';
  });
  private readonly last = signal<{ key: string; value: Balance } | null>(null);
  private revision = 0;
  readonly value = computed(() => {
    const last = this.last();
    return last?.key === this.key() ? last.value : null;
  });

  constructor() {
    const refresh = () => { if (document.visibilityState === 'visible') void this.read().catch(() => undefined); };
    effect(() => {
      if (this.key()) untracked(refresh);
      else this.last.set(null);
    });
    effect(onCleanup => {
      const event = this.realtime.event();
      if (!event || !['WalletChanged', 'Synced'].includes(event.name)) return;
      const timer = setTimeout(refresh, 120);
      onCleanup(() => clearTimeout(timer));
    });
    document.addEventListener('visibilitychange', refresh);
    const fallback = setInterval(() => {
      if (this.realtime.state() !== 'connected') refresh();
    }, 20_000);
    inject(DestroyRef).onDestroy(() => {
      clearInterval(fallback);
      document.removeEventListener('visibilitychange', refresh);
    });
  }

  private async read() {
    const key = this.key();
    if (!key) return;
    const revision = ++this.revision;
    const value = await this.api.get<Balance>('/wallet/balance');
    if (this.key() === key && revision === this.revision)
      this.last.set({ key, value });
  }
}
