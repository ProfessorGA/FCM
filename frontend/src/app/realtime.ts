import { effect, inject, Injectable, signal } from '@angular/core';
import { HubConnection, HubConnectionBuilder, HubConnectionState, LogLevel } from '@microsoft/signalr';
import { Api, ConnectionState, query, Session, SessionStore } from './core';

const events = [
  'MessageCreated', 'MessageUpdated', 'MessageDeleted', 'ReactionChanged', 'TypingChanged',
  'ReadReceiptUpdated', 'PresenceChanged', 'GameInvitationReceived', 'GameStateChanged',
  'PlayerReconnected', 'NotificationCreated', 'SessionRevoked', 'ActivityChanged', 'ConversationChanged',
];

export interface RealtimeEvent { name: string; payload: unknown; received: number }
type SubscriptionKind = 'Conversation' | 'Room';

@Injectable({ providedIn: 'root' })
export class Realtime {
  private readonly api = inject(Api);
  private readonly session = inject(SessionStore);
  private activeId = '';
  private connection?: HubConnection;
  private pending?: Promise<void>;
  private retry?: ReturnType<typeof setTimeout>;
  private cursor: string | null = null;
  private generation = 0;
  private attempts = 0;
  private syncListeners = new Set<() => Promise<void>>();
  private memberships = new Map<SubscriptionKind, Set<string>>();
  readonly state = signal<ConnectionState>('connecting');
  readonly event = signal<RealtimeEvent | null>(null);
  readonly presence = signal<Record<string, boolean>>({});
  readonly unreadNotifications = signal(0);

  constructor() {
    this.activeId = this.session.current()?.id ?? '';
    queueMicrotask(() => this.start());
    effect(() => {
      const active = this.session.current();
      if (active?.id === this.activeId) return;
      this.activeId = active?.id ?? '';
      this.memberships.clear();
      this.cursor = null;
      this.syncListeners.clear();
      this.event.set(null);
      this.presence.set({});
      this.unreadNotifications.set(0);
      void this.stop().then(() => {
        if (active?.id === this.activeId) this.start();
      });
      if (!active) this.state.set('expired');
    });
    globalThis.addEventListener('offline', () => {
      this.state.set('offline');
      void this.stop();
    });
    globalThis.addEventListener('online', () => this.start());
    document.addEventListener('visibilitychange', () => {
      if (document.visibilityState === 'hidden') void this.stop();
      else this.start();
    });
  }

  syncWith(listener: () => Promise<void>): () => void {
    this.syncListeners.add(listener);
    return () => this.syncListeners.delete(listener);
  }

  watch(kind: SubscriptionKind, id: string): () => void {
    const subscriptions = this.memberships.get(kind) ?? new Set<string>();
    subscriptions.add(id);
    this.memberships.set(kind, subscriptions);
    if (this.connection?.state === HubConnectionState.Connected) {
      void this.connection.invoke('Join' + kind, id).catch(() => undefined);
    }
    return () => {
      subscriptions.delete(id);
      if (this.connection?.state === HubConnectionState.Connected) {
        void this.connection.invoke('Leave' + kind, id).catch(() => undefined);
      }
    };
  }

  invoke(method: string, ...args: unknown[]) {
    return this.connection?.state === HubConnectionState.Connected
      ? this.connection.invoke(method, ...args).catch(() => undefined)
      : Promise.resolve(undefined);
  }

  async refreshUnreadNotifications() {
    const active = this.session.current();
    if (active?.mode !== 'main') return;
    const items = await this.api.get<{ readAt: string | null }[]>('/notifications');
    if (this.session.current()?.id === active.id) this.setUnreadNotifications(items);
  }

  setUnreadNotifications(items: { readAt: string | null }[]) {
    this.unreadNotifications.set(items.filter(item => !item.readAt).length);
  }

  private canStart() {
    return this.activeId && navigator.onLine && document.visibilityState !== 'hidden';
  }

  private start() {
    if (!this.canStart() || this.connection || this.pending) return;
    this.clearRetry();
    const generation = this.generation;
    const connection = new HubConnectionBuilder()
      .withUrl(this.api.hubOrigin + '/hubs/realtime', { withCredentials: true })
      .configureLogging(LogLevel.Error)
      .withAutomaticReconnect({
        nextRetryDelayInMilliseconds: context => context.previousRetryCount < 5
          ? this.delay(context.previousRetryCount)
          : null,
      })
      .build();
    this.connection = connection;
    for (const name of events) {
      connection.on(name, payload => {
        if (generation !== this.generation) return;
        if (name === 'SessionRevoked') this.session.expire();
        else {
          if (name === 'PresenceChanged' && typeof payload?.userId === 'string') {
            this.presence.update(previous => ({ ...previous, [payload.userId]: !!payload.isOnline }));
          }
          if (name === 'NotificationCreated') void this.refreshUnreadNotifications().catch(() => undefined);
          this.event.set({ name, payload, received: performance.now() });
        }
      });
    }
    connection.onreconnecting(() => {
      if (generation === this.generation) this.state.set('reconnecting');
    });
    connection.onreconnected(() => {
      void this.synchronize(generation).catch(() => this.recover(generation));
    });
    connection.onclose(() => {
      if (generation !== this.generation) return;
      this.connection = undefined;
      this.schedule();
    });
    this.state.set(this.attempts ? 'reconnecting' : 'connecting');
    this.pending = connection.start()
      .then(() => this.synchronize(generation))
      .catch(() => this.recover(generation))
      .finally(() => {
        this.pending = undefined;
        if (!this.connection && this.canStart() && !this.retry) this.start();
      });
  }

  private async synchronize(generation: number) {
    if (generation !== this.generation) return;
    this.state.set('syncing');
    const active = await this.session.refresh();
    if (generation !== this.generation || !active || active.id !== this.activeId) return;
    await this.restore(active);
    if (generation !== this.generation) return;
    await Promise.all([...this.syncListeners].map(listener => listener()));
    if (generation !== this.generation) return;
    this.attempts = 0;
    this.state.set('connected');
    this.event.set({ name: 'Synced', payload: null, received: performance.now() });
  }

  private async restore(active: Session) {
    if (active.mode === 'main') {
      let more = false;
      do {
        const batch = await this.api.get<{ items: unknown[]; nextCursor?: string | number; hasMore?: boolean }>(
          '/conversations/events' + query({ after: this.cursor }),
        );
        const cursor = batch.nextCursor === undefined ? null : String(batch.nextCursor);
        more = !!cursor && cursor !== this.cursor && !!batch.hasMore;
        this.cursor = cursor ?? this.cursor;
      } while (more && active.id === this.activeId);
      await this.refreshUnreadNotifications();
    }
    for (const [kind, ids] of this.memberships) {
      for (const id of ids) {
        await this.invoke('Join' + kind, id);
      }
    }
  }

  private async recover(generation: number) {
    if (this.generation !== generation) return;
    await this.stop();
    this.schedule();
  }

  private async stop() {
    this.generation++;
    this.clearRetry();
    const connection = this.connection;
    this.connection = undefined;
    if (connection) await connection.stop().catch(() => undefined);
  }

  private schedule() {
    if (!this.canStart() || this.retry) return;
    this.state.set('degraded');
    this.retry = setTimeout(() => {
      this.retry = undefined;
      this.start();
    }, this.delay(this.attempts++));
  }

  private clearRetry() {
    if (this.retry) clearTimeout(this.retry);
    this.retry = undefined;
  }

  private delay(attempt: number) {
    return Math.min(30000, 750 * (2 ** Math.min(attempt, 6))) + Math.floor(Math.random() * 900);
  }
}
