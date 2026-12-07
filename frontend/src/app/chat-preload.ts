import { effect, inject, Injectable } from '@angular/core';
import type { Conversation } from './chat';
import { Api, SessionStore } from './core';
import { Realtime } from './realtime';

@Injectable({ providedIn: 'root' })
export class ChatPreload {
  private readonly api = inject(Api);
  private readonly session = inject(SessionStore);
  private readonly realtime = inject(Realtime);
  private ready?: { key: string; until: number; list: Promise<Conversation[]> };

  constructor() {
    effect(() => {
      const key = this.sessionKey();
      const event = this.realtime.event();
      if (this.ready?.key !== key || event && [
        'MessageCreated', 'MessageUpdated', 'MessageDeleted', 'ConversationChanged', 'ReadReceiptUpdated',
      ].includes(event.name)) this.ready = undefined;
    });
  }

  warm() {
    const key = this.sessionKey();
    if (!key || document.visibilityState !== 'visible') return;
    void import('./chat').catch(() => undefined);
    if (this.ready?.key === key && this.ready.until > Date.now()) return;
    const list = this.api.get<Conversation[]>('/conversations');
    const pending = this.ready = { key, until: Date.now() + 8000, list };
    void list.catch(() => { if (this.ready === pending) this.ready = undefined; });
  }

  read(useWarm: boolean) {
    const previous = this.ready;
    this.ready = undefined;
    return useWarm && previous?.key === this.sessionKey() && previous.until > Date.now()
      ? previous.list : this.api.get<Conversation[]>('/conversations');
  }

  private sessionKey() {
    const active = this.session.current();
    return active?.mode === 'main' ? active.sessionId ?? active.id : '';
  }
}
