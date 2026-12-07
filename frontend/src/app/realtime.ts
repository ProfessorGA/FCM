import { HttpErrorResponse } from '@angular/common/http';
import { DestroyRef, effect, inject, Injectable, signal } from '@angular/core';
import { HubConnection, HubConnectionBuilder, HubConnectionState, LogLevel } from '@microsoft/signalr';
import { Api, ConnectionState, query, Session, SessionStore } from './core';

const events = [
  'MessageCreated', 'MessageUpdated', 'MessageDeleted', 'ReactionChanged', 'TypingChanged',
  'ReadReceiptUpdated', 'PresenceChanged', 'GameInvitationReceived', 'GameStateChanged',
  'PlayerReconnected', 'NotificationCreated', 'SessionRevoked', 'ActivityChanged', 'ConversationChanged',
  'StudioBoardChanged', 'NotificationRead', 'WalletChanged',
];

export interface RealtimeEvent { name: string; payload: unknown; received: number }
export type PresenceState = 'active' | 'idle' | 'offline' | 'unavailable';
interface PresencePeer { userId: string; state: PresenceState }
interface UnreadChats { total: number; direct: number; group: number; messageUnread?: boolean; refreshInSeconds?: number }
interface IncomingMessage { id: string; conversationId: string }
const noUnreadChats: UnreadChats = { total: 0, direct: 0, group: 0 };
const unreadChatEvents = new Set(['MessageCreated', 'MessageDeleted', 'ReadReceiptUpdated', 'ConversationChanged']);
function sessionKey(active: Session | null) {
  return active && active.mode !== 'limited' ? active.sessionId ?? active.id : '';
}

type SubscriptionKind = 'Conversation' | 'Room' | 'Investigation';

@Injectable({ providedIn: 'root' })
export class Realtime {
  private readonly api = inject(Api);
  private readonly session = inject(SessionStore);
  private activeKey = '';
  private connection?: HubConnection;
  private pending?: Promise<void>;
  private stopping?: Promise<void>;
  private retry?: ReturnType<typeof setTimeout>;
  private cursor: string | null = null;
  private generation = 0;
  private syncRevision = 0;
  private attempts = 0;
  private changedDuringSync = false;
  private unreadRevision = 0;
  private notificationRevision = 0;
  private unreadTimer?: ReturnType<typeof setTimeout>;
  private unreadExpiry?: ReturnType<typeof setTimeout>;
  private incomingMessage: IncomingMessage | null = null;
  private lastInteraction = Date.now();
  private presenceRevision = 0;
  private backgroundStop?: ReturnType<typeof setTimeout>;
  private syncListeners = new Map<() => Promise<void>, string>();
  private memberships = new Map<SubscriptionKind, Set<string>>();
  readonly state = signal<ConnectionState>('connecting');
  readonly event = signal<RealtimeEvent | null>(null);
  readonly presence = signal<Record<string, PresenceState>>({});
  readonly unreadNotifications = signal(0);
  readonly unreadChats = signal<UnreadChats>(noUnreadChats);
  readonly chatNotice = signal<{ conversationId: string } | null>(null);

  constructor() {
    this.activeKey = sessionKey(this.session.current());
    queueMicrotask(() => this.start());
    effect(() => {
      const id = sessionKey(this.session.current());
      if (id === this.activeKey) return;
      this.activeKey = id;
      this.memberships.clear();
      this.cursor = null;
      this.event.set(null);
      this.presence.set({});
      this.unreadNotifications.set(0);
      this.notificationRevision++;
      this.unreadRevision++;
      clearTimeout(this.unreadTimer);
      clearTimeout(this.unreadExpiry);
      this.incomingMessage = null;
      this.unreadChats.set(noUnreadChats);
      this.chatNotice.set(null);
      this.attempts = 0;
      if (!id) this.state.set('expired');
      void this.stop().then(() => this.start());
    });
    effect(() => {
      const unread = this.session.current()?.mode === 'main' ? this.unreadChats().total : 0;
      void navigator.setAppBadge?.(unread).catch(() => undefined);
    });
    globalThis.addEventListener('offline', () => {
      this.state.set('offline');
      this.presence.set({});
      this.event.set(null);
      void this.stop();
    });
    globalThis.addEventListener('online', () => this.resume());
    const rememberInteraction = () => {
      const wasIdle = Date.now() - this.lastInteraction >= 45000;
      this.lastInteraction = Date.now();
      if (wasIdle) this.reportPresence();
    };
    document.addEventListener('pointerdown', rememberInteraction, { passive: true });
    document.addEventListener('keydown', rememberInteraction);
    document.addEventListener('visibilitychange', () => {
      clearTimeout(this.backgroundStop);
      if (document.visibilityState === 'hidden') {
        this.event.set(null);
        this.presence.set({});
        this.reportPresence();
        this.backgroundStop = setTimeout(() => void this.stop(), 45000);
      } else {
        void this.refreshUnreadChats().catch(() => undefined);
        void this.refreshUnreadNotifications().catch(() => undefined);
        this.resume();
        this.reportPresence();
        void this.refreshPresence().catch(() => undefined);
      }
    });
    const heartbeat = setInterval(() => {
      if (document.visibilityState === 'visible') this.reportPresence();
    }, 20000);
    const unreadFallback = setInterval(() => {
      if (this.canStart() && this.session.current()?.mode === 'main' && this.state() !== 'connected') {
        void this.refreshUnreadChats().catch(() => undefined);
        void this.refreshUnreadNotifications().catch(() => undefined);
      }
    }, 15000);
    inject(DestroyRef).onDestroy(() => {
      clearInterval(unreadFallback);
      clearInterval(heartbeat);
      clearTimeout(this.backgroundStop);
      clearTimeout(this.unreadTimer);
      clearTimeout(this.unreadExpiry);
      document.removeEventListener('pointerdown', rememberInteraction);
      document.removeEventListener('keydown', rememberInteraction);
    });
  }

  reconnect() {
    this.state.set('reconnecting');
    void this.stop().then(() => this.resume());
  }

  syncWith(listener: () => Promise<void>): () => void {
    this.syncListeners.set(listener, sessionKey(this.session.current()));
    return () => this.syncListeners.delete(listener);
  }

  watch(kind: SubscriptionKind, id: string): () => void {
    const subscriptions = this.memberships.get(kind) ?? new Set<string>();
    subscriptions.add(id);
    this.memberships.set(kind, subscriptions);
    this.updateMembership('Join' + kind, id);
    return () => {
      subscriptions.delete(id);
      if (kind === 'Investigation') this.updateMembership('LeaveInvestigation');
      else this.updateMembership('Leave' + kind, id);
    };
  }

  private updateMembership(method: string, ...args: string[]) {
    if (this.connection?.state === HubConnectionState.Connected)
      void this.connection.invoke(method, ...args).catch(() => undefined);
  }

  invoke(method: string, ...args: unknown[]) {
    return this.state() === 'connected' && this.connection?.state === HubConnectionState.Connected
      ? this.connection.invoke(method, ...args).catch(() => undefined)
      : Promise.resolve(undefined);
  }

  async refreshUnreadNotifications() {
    const active = this.session.current();
    if (active?.mode !== 'main') return;
    const revision = ++this.notificationRevision;
    const { count } = await this.api.get<{ count: number }>('/notifications/unread');
    if (revision === this.notificationRevision && sessionKey(this.session.current()) === sessionKey(active))
      this.unreadNotifications.set(count);
  }

  async refreshUnreadChats() {
    const active = this.session.current();
    if (active?.mode !== 'main') return;
    const revision = ++this.unreadRevision;
    const incoming = this.incomingMessage;
    let summary: UnreadChats;
    try {
      summary = await this.api.get<UnreadChats>('/conversations/unread' + query({ messageId: incoming?.id, includeExpiry: 'true' }));
    } catch (error) {
      if (!(error instanceof HttpErrorResponse) || error.status !== 403) throw error;
      summary = noUnreadChats;
    }
    if (revision !== this.unreadRevision || sessionKey(this.session.current()) !== sessionKey(active)) return;
    if (incoming === this.incomingMessage) this.incomingMessage = null;
    this.unreadChats.set(summary);
    if (incoming && summary.messageUnread) this.chatNotice.set({ conversationId: incoming.conversationId });
    if (!summary.total) this.chatNotice.set(null);
    clearTimeout(this.unreadExpiry);
    if (summary.refreshInSeconds != null) {
      this.unreadExpiry = setTimeout(() => void this.refreshUnreadChats().catch(() => undefined),
        Math.min(43200, Math.max(1, summary.refreshInSeconds)) * 1000);
    }
  }

  private scheduleUnreadChats(message?: IncomingMessage) {
    if (this.session.current()?.mode !== 'main') return;
    if (message) this.incomingMessage = message;
    clearTimeout(this.unreadTimer);
    this.unreadTimer = setTimeout(() => void this.refreshUnreadChats().catch(() => undefined), 140);
  }

  private canStart() {
    return this.activeKey !== '' && navigator.onLine && document.visibilityState !== 'hidden';
  }

  private resume() {
    if (this.stopping) void this.stopping.then(() => this.start());
    else this.start();
  }

  private start() {
    if (!this.canStart() || this.connection || this.pending || this.stopping) return;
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
        if (!this.isCurrent(connection, generation)) return;
        if (name === 'SessionRevoked') {
          if (typeof payload?.sessionId === 'string' && payload.sessionId === this.session.current()?.sessionId)
            this.session.expire();
          return;
        }
        if (name === 'PresenceChanged' && typeof payload?.userId === 'string') {
          this.presenceRevision++;
          const state = ['active', 'idle', 'offline', 'unavailable'].includes(payload.state)
            ? payload.state : payload.isOnline ? 'active' : 'offline';
          this.presence.update(previous => ({ ...previous, [payload.userId]: state }));
        }
        if (this.state() !== 'connected') {
          if (name !== 'PresenceChanged' && name !== 'TypingChanged') this.changedDuringSync = true;
          return;
        }
        if (name === 'NotificationCreated' || name === 'NotificationRead')
          void this.refreshUnreadNotifications().catch(() => undefined);
        if (unreadChatEvents.has(name)) {
          this.scheduleUnreadChats(name === 'MessageCreated' && typeof payload?.messageId === 'string' && typeof payload.conversationId === 'string'
            ? { id: payload.messageId, conversationId: payload.conversationId } : undefined);
        }
        this.event.set({ name, payload, received: performance.now() });
      });
    }

    connection.onreconnecting(() => {
      if (!this.isCurrent(connection, generation)) return;
      this.syncRevision++;
      this.presence.set({});
      this.event.set(null);
      this.state.set('reconnecting');
    });
    connection.onreconnected(() => {
      void this.synchronize(connection, generation).catch(() => this.recover(connection, generation));
    });
    connection.onclose(() => {
      void this.recover(connection, generation);
    });

    this.state.set(this.attempts ? 'reconnecting' : 'connecting');
    this.pending = connection.start()
      .then(() => this.synchronize(connection, generation))
      .catch(() => this.recover(connection, generation))
      .finally(() => {
        this.pending = undefined;
        if (!this.connection && this.canStart() && !this.retry) this.start();
      });
  }

  private async synchronize(connection: HubConnection, generation: number) {
    if (!this.isCurrent(connection, generation)) return;
    const revision = ++this.syncRevision;
    const current = () => this.isCurrent(connection, generation) && this.syncRevision === revision
      && connection.state === HubConnectionState.Connected;

    this.state.set('syncing');
    try {
      const active = await this.session.refresh();
      if (!current() || !active || sessionKey(active) !== this.activeKey) return;

      await this.restoreSubscriptions(connection, current);
      for (let pass = 0; pass < 2 && current(); pass++) {
        this.changedDuringSync = false;
        await this.restoreState(active, current);
        if (!current()) return;
        await this.refreshOpenViews();
        if (!this.changedDuringSync) break;
      }

      if (!current()) return;
      this.attempts = 0;
      this.state.set('connected');
      this.reportPresence();
      void this.refreshPresence().catch(() => undefined);
      this.event.set({ name: 'Synced', payload: null, received: performance.now() });
      if (this.changedDuringSync) void this.refreshOpenViews().catch(() => undefined);
    } catch (error) {
      if (current()) throw error;
    }
  }

  private async restoreSubscriptions(connection: HubConnection, current: () => boolean) {
    const memberships = [...this.memberships].flatMap(([kind, ids]) => [...ids].map(id => ({ kind, id })));
    for (const { kind, id } of memberships) {
      if (!current()) return;
      if (!this.memberships.get(kind)?.has(id)) continue;
      try {
        await connection.invoke('Join' + kind, id);
      } catch {
        // Authoritative HTTP refresh handles rooms and conversations the account no longer belongs to.
      }
    }
  }

  private async restoreState(active: Session, current: () => boolean) {
    if (active.mode !== 'main') return;
    try {
      let more = false;
      do {
        const batch = await this.api.get<{ items: unknown[]; nextCursor?: string | number; hasMore?: boolean }>(
          '/conversations/events' + query({ after: this.cursor }),
        );
        if (!current()) return;
        const cursor = batch.nextCursor === undefined ? null : String(batch.nextCursor);
        more = !!cursor && cursor !== this.cursor && !!batch.hasMore;
        this.cursor = cursor ?? this.cursor;
      } while (more);
    } catch (error) {
      if (!(error instanceof HttpErrorResponse) || error.status !== 403) throw error;
      if (current()) this.cursor = null;
    }
    if (current()) await Promise.all([this.refreshUnreadNotifications(), this.refreshUnreadChats().catch(() => undefined)]);
  }

  private async refreshOpenViews() {
    await Promise.all([...this.syncListeners]
      .filter(([, owner]) => owner === this.activeKey)
      .map(([listener]) => listener()));
  }

  private reportPresence() {
    if (this.session.current()?.mode !== 'main' || this.connection?.state !== HubConnectionState.Connected) return;
    const visible = document.visibilityState === 'visible';
    void this.connection.invoke('ReportPresence', visible, Date.now() - this.lastInteraction < 45000).catch(() => undefined);
  }

  private async refreshPresence() {
    const active = this.session.current();
    if (active?.mode !== 'main' || !this.canStart()) return;
    const revision = this.presenceRevision;
    const peers = await this.api.get<PresencePeer[]>('/presence');
    if (revision === this.presenceRevision && sessionKey(this.session.current()) === sessionKey(active) && Array.isArray(peers))
      this.presence.set(Object.fromEntries(peers.map(peer => [peer.userId, peer.state])));
  }

  private isCurrent(connection: HubConnection, generation: number) {
    return this.connection === connection && generation === this.generation
      && sessionKey(this.session.current()) === this.activeKey;
  }

  private async recover(connection: HubConnection, generation: number) {
    if (!this.isCurrent(connection, generation)) return;
    const stopped = this.stop();
    const recoveryGeneration = this.generation;
    await stopped;
    if (recoveryGeneration !== this.generation || !this.canStart()) return;

    // A rejected WebSocket handshake has no reliable browser-visible HTTP status.
    // Confirm session validity before retrying the transport.
    try {
      const active = await this.session.refresh();
      if (!active || sessionKey(active) !== this.activeKey) return;
    } catch {
      // The transport and the regular API can both be unavailable during a restart.
    }
    if (recoveryGeneration === this.generation) this.schedule();
  }

  private stop() {
    this.generation++;
    this.syncRevision++;
    this.clearRetry();
    const connection = this.connection;
    this.connection = undefined;
    if (!connection) return this.stopping ?? Promise.resolve();
    const stopped = connection.stop().catch(() => undefined).finally(() => {
      if (this.stopping === stopped) this.stopping = undefined;
    });
    this.stopping = stopped;
    return stopped;
  }

  private schedule() {
    if (!this.canStart() || this.connection || this.retry) return;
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
