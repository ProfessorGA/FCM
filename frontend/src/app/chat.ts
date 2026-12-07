import { DatePipe, NgTemplateOutlet } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, computed, DestroyRef, effect, inject, Injectable, signal, viewChild, ElementRef } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { ArrowDown, ArrowLeft, CircleHelp, Inbox, LucideAngularModule, MessageCircle, Pin, Plus, Search, Send, Settings2, Users, X } from 'lucide-angular';
import { Api, errorMessage, query, SessionStore } from './core';
import { Realtime } from './realtime';
import { PresenceBadge } from './presence-badge';
import { ChatMedia } from './chat-media';
import { ChatPreload } from './chat-preload';
import type { Friends, Person } from './workspace';

export interface Conversation {
  id: string;
  title: string;
  kind: string;
  peerId?: string;
  isPinned: boolean;
  unreadCount: number;
  lastMessageAt: string | null;
  lastMessage: string | null;
  retentionHours: number | null;
  archivedAt?: string | null;
}
interface Reaction { emoji: string; count: number; mine: boolean }
interface Message {
  id: string;
  conversationId: string;
  senderId: string;
  senderName: string;
  body: string | null;
  createdAt: string;
  editedAt: string | null;
  deletedAt: string | null;
  replyToId: string | null;
  clientOperationId: string;
  reactions: Reaction[];
  isRead: boolean;
  isUnread: boolean;
  attachmentKind?: 'photo' | 'audio' | 'video';
  attachmentExpiresAt?: string;
}
interface ThreadPage { items: Message[]; nextCursor: string | null }
interface PendingMessage {
  conversationId: string;
  clientOperationId: string;
  body: string;
  replyToId: string | null;
  state: 'pending' | 'failed';
  retryOnConnect: boolean;
  quoteVersion?: string;
}
interface Member { user: Person; role: string; joinedAt: string }
interface ChatWallet {
  balance: number;
  unlimited: boolean;
  freeMessages: number;
  textPrice: { version: string; coins: number };
}

const graphemes = typeof Intl.Segmenter === 'function' ? new Intl.Segmenter(undefined, { granularity: 'grapheme' }) : null;

@Injectable({ providedIn: 'root' })
class ChatMemory {
  private readonly session = inject(SessionStore);
  private owner = this.session.current()?.id;
  readonly drafts = new Map<string, string>();
  readonly pending = signal<PendingMessage[]>([]);

  constructor() {
    effect(() => {
      const owner = this.session.current()?.id;
      if (owner === this.owner) return;
      this.owner = owner;
      this.drafts.clear();
      this.pending.set([]);
    });
  }

  replace(message: PendingMessage, state: 'pending' | 'failed', retryOnConnect: boolean) {
    this.pending.update(previous => previous.map(item => item.clientOperationId === message.clientOperationId
      ? { ...item, state, retryOnConnect } : item));
  }

  remove(operationId: string) {
    this.pending.update(previous => previous.filter(item => item.clientOperationId !== operationId));
  }
}

@Component({
  selector: 'fcm-chat',
  imports: [DatePipe, NgTemplateOutlet, FormsModule, RouterLink, LucideAngularModule, PresenceBadge, ChatMedia],
  templateUrl: './chat.html',
})
export class Chat {
  private readonly api = inject(Api);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly destroyed = inject(DestroyRef);
  readonly realtime = inject(Realtime);
  private readonly memory = inject(ChatMemory);
  private readonly preload = inject(ChatPreload);
  readonly session = inject(SessionStore);
  readonly icons = { ArrowDown, ArrowLeft, CircleHelp, Inbox, MessageCircle, Pin, Plus, Search, Send, Settings2, Users, X };
  readonly conversationId = signal(this.route.snapshot.paramMap.get('id'));
  readonly conversations = signal<Conversation[]>([]);
  readonly current = computed(() => this.conversations().find(item => item.id === this.conversationId()));
  readonly groupTab = computed(() => {
    const current = this.current();
    return current ? this.isGroup(current) : this.route.snapshot.data['page'] === 'groups';
  });
  readonly filtered = computed(() => this.conversations().filter(item => this.isGroup(item) === this.groupTab()));
  readonly messages = signal<Message[]>([]);
  readonly highlighted = signal<ReadonlySet<string>>(new Set());
  readonly firstHighlighted = computed(() => this.messages().find(message => this.isHighlighted(message))?.id);
  readonly pending = computed(() => this.memory.pending().filter(message => message.conversationId === this.conversationId()));
  readonly pagination = signal<string | null>(null);
  readonly loading = signal(true);
  readonly loadingThread = signal(false);
  readonly historyRestricted = signal(false);
  readonly busy = signal(false);
  readonly problem = signal('');
  readonly feedback = signal('');
  readonly wallet = signal<ChatWallet | null>(null);
  readonly reply = signal<Message | null>(null);
  readonly editing = signal<Message | null>(null);
  readonly emojiFor = signal<string | null>(null);
  readonly actionFor = signal<string | null>(null);
  readonly typing = signal(false);
  readonly groupPanel = signal(false);
  readonly groupCreate = signal(false);
  readonly showConversations = signal(!this.conversationId());
  readonly findOpen = signal(false);
  readonly awayFromLatest = signal(false);
  readonly members = signal<Member[]>([]);
  readonly friends = signal<Person[]>([]);
  readonly emojis = ['👍', '❤️', '😂', '🎉', '🙌', '😮'];
  readonly log = viewChild<ElementRef<HTMLDivElement>>('messageLog');
  private refreshTimer?: ReturnType<typeof setTimeout>;
  private typingTimer?: ReturnType<typeof setTimeout>;
  private otherTypingTimer?: ReturnType<typeof setTimeout>;
  private typingActive = false;
  private requestVersion = 0;
  private readingConversation: string | null = null;
  private listVersion = 0;
  private operationInProgress = new Set<string>();
  private readonly draftValue = signal('');
  private walletRequest = 0;
  get draft() { return this.draftValue(); }
  set draft(value: string) { this.draftValue.set(value); }
  readonly characterCount = computed(() => {
    if (!graphemes) return null;
    const body = this.draft.trim().normalize('NFC');
    return Array.from(graphemes.segment(body)).length;
  });
  readonly coinQuote = computed(() => {
    const wallet = this.wallet();
    const count = this.characterCount();
    if (wallet === null || count === null) return null;
    if (wallet.unlimited || wallet.balance === 0 && count <= 100 && wallet.freeMessages > 0) return 0;
    return Math.ceil(count / 100) * wallet.textPrice.coins;
  });
  editText = '';
  threadQuery = '';
  activeQuery = '';
  groupName = '';
  groupHours = 'default';
  retentionHours = '';
  inviteId = '';
  chosenFriends: Record<string, boolean> = {};

  constructor() {
    const routeSub = this.route.paramMap.subscribe(params => this.select(params.get('id')));
    const disconnect = this.realtime.syncWith(async () => {
      try {
        await this.refreshLists();
        await this.refreshThread({ markRead: true });
      } catch (error) {
        if (this.historyRestricted() || (error instanceof HttpErrorResponse && error.status === 404)) return;
        throw error;
      }
      const active = new Set(this.conversations().filter(item => !item.archivedAt).map(item => item.id));
      const retryable = this.memory.pending().filter(item => item.retryOnConnect && active.has(item.conversationId));
      await Promise.allSettled(retryable.map(item => this.send(item)));
    });
    this.destroyed.onDestroy(() => {
      disconnect();
      routeSub.unsubscribe();
      this.stopTyping();
      clearTimeout(this.refreshTimer);
      clearTimeout(this.otherTypingTimer);
    });
    effect(() => {
      if (this.log() && !this.showConversations()) this.scrollToLatest();
    });
    effect(() => {
      const event = this.realtime.event();
      if (!event || event.name === 'Synced') return;
      const payload = event.payload as { conversationId?: string; userId?: string; isTyping?: boolean } | null;
      if (event.name === 'TypingChanged') {
        if (payload?.conversationId !== this.conversationId() || payload?.userId === this.session.current()?.ownerId) return;
        this.typing.set(!!payload?.isTyping);
        clearTimeout(this.otherTypingTimer);
        if (payload?.isTyping) this.otherTypingTimer = setTimeout(() => this.typing.set(false), 4500);
        return;
      }
      if (!['MessageCreated', 'MessageDeleted', 'MessageUpdated', 'ReactionChanged', 'ReadReceiptUpdated', 'NotificationCreated', 'ConversationChanged'].includes(event.name)) return;
      clearTimeout(this.refreshTimer);
      this.refreshTimer = setTimeout(() => {
        void this.refreshLists().catch(() => undefined);
        if (!payload?.conversationId || payload.conversationId === this.conversationId()) {
          void this.refreshThread({ markRead: event.name === 'MessageCreated' }).catch(() => undefined);
        }
      }, 110);
    });
    void this.reload(true);
    void this.refreshWallet();
  }

  async reload(initial = false) {
    this.loading.set(true);
    this.problem.set('');
    try {
      await this.refreshLists(initial);
      if (!initial) await this.refreshThread({ markRead: true });
    } catch (error) {
      this.problem.set(errorMessage(error));
    } finally {
      this.loading.set(false);
    }
  }

  isGroup(item: Conversation) { return item.kind.toLowerCase() === 'group'; }
  mine(item: Message) { return this.session.current()?.ownerId === item.senderId; }
  isHighlighted(item: Message) { return !item.deletedAt && this.highlighted().has(item.id); }
  repliedTo(id: string) { return this.messages().find(message => message.id === id); }
  isRoomLink(body: string | null) { return !!body && /^\/join\/[A-HJ-NP-Z2-9]{7}$/i.test(body); }
  myRole() { return this.members().find(member => member.user.id === this.session.current()?.ownerId)?.role ?? ''; }

  openConversation(item: Conversation) {
    this.showConversations.set(false);
    if (item.id === this.conversationId()) void this.refreshThread({ markRead: true, scroll: true }).catch(() => undefined);
  }

  toggleFind() {
    this.findOpen.update(value => !value);
    if (!this.findOpen() && this.activeQuery) {
      this.threadQuery = '';
      void this.searchMessages();
    }
  }

  jumpToLatest() { this.scrollToLatest(); }

  messageScrolled() {
    const log = this.log()?.nativeElement;
    if (!log || this.showConversations()) return;
    const atLatest = log.scrollHeight - log.scrollTop - log.clientHeight < 48;
    this.awayFromLatest.set(!atLatest);
    if (atLatest) void this.acknowledgeVisible();
  }

  changeDraft(value: string) {
    this.draft = value;
    const id = this.conversationId();
    if (!id) return;
    this.memory.drafts.set(id, value);
    if (!value) {
      this.stopTyping();
      return;
    }
    if (!this.typingActive) {
      this.typingActive = true;
      void this.realtime.invoke('SetTyping', id, true);
    }
    clearTimeout(this.typingTimer);
    this.typingTimer = setTimeout(() => this.stopTyping(), 3000);
  }

  composeKey(event: KeyboardEvent) {
    if (event.key !== 'Enter' || event.shiftKey || event.isComposing || event.keyCode === 229 ||
        matchMedia('(pointer: coarse)').matches) return;
    event.preventDefault();
    this.enqueue();
  }

  enqueue() {
    const id = this.conversationId();
    const body = this.draft.trim();
    if (!id || this.current()?.archivedAt || !body || body.length > 4000) return;
    const message: PendingMessage = {
      conversationId: id, clientOperationId: crypto.randomUUID(), body, replyToId: this.reply()?.id ?? null,
      state: 'pending', retryOnConnect: false, quoteVersion: this.wallet()?.textPrice.version,
    };
    this.memory.pending.update(items => [...items, message]);
    this.changeDraft('');
    this.reply.set(null);
    this.scrollToLatest();
    void this.send(message);
  }

  async send(message: PendingMessage, explicitRetry = false) {
    if (this.operationInProgress.has(message.clientOperationId)) return;
    const sessionId = this.session.current()?.id;
    this.operationInProgress.add(message.clientOperationId);
    this.memory.replace(message, 'pending', false);
    try {
      const posted = await this.api.post<Message>('/conversations/' + message.conversationId + '/messages', {
        body: message.body, clientOperationId: message.clientOperationId, replyToId: message.replyToId,
        quoteVersion: explicitRetry ? this.wallet()?.textPrice.version : message.quoteVersion,
      });
      if (sessionId !== this.session.current()?.id) return;
      if (posted?.id && this.conversationId() === message.conversationId && !this.activeQuery) {
        this.messages.update(current => this.mergeMessages(current, [posted]));
      }
      this.memory.remove(message.clientOperationId);
      if (this.conversationId() === message.conversationId) {
        void this.refreshThread({ scroll: true }).catch(() => undefined);
      }
      void this.refreshLists().catch(() => undefined);
      void this.refreshWallet();
    } catch (error) {
      if (sessionId !== this.session.current()?.id) return;
      const transient = !(error instanceof HttpErrorResponse) || error.status === 0 || error.status >= 500;
      this.memory.replace(message, 'failed', transient);
      if (error instanceof HttpErrorResponse && error.status === 409) void this.refreshWallet();
      if (!transient) this.problem.set(errorMessage(error, 'The message could not be sent.'));
    } finally {
      this.operationInProgress.delete(message.clientOperationId);
    }
  }

  discard(message: PendingMessage) { this.memory.remove(message.clientOperationId); }

  attachmentUrl(message: Message) { return this.api.origin + '/api/v1/chat/attachments/' + message.id + '/content'; }

  attachmentExpired(message: Message) {
    return !!message.attachmentExpiresAt && new Date(message.attachmentExpiresAt).getTime() <= Date.now();
  }

  attachmentSent() {
    this.reply.set(null);
    void this.refreshLists().catch(() => undefined);
    void this.refreshThread({ scroll: true }).catch(() => undefined);
    void this.refreshWallet();
  }

  async searchMessages() {
    this.activeQuery = this.threadQuery.trim();
    await this.run(async () => {
      this.messages.set([]);
      this.pagination.set(null);
      await this.refreshThread({ scroll: !this.activeQuery });
    });
  }

  async moreMessages() {
    const before = this.pagination();
    const id = this.conversationId();
    if (!id || !before) return;
    await this.run(async () => {
      const result = await this.api.get<ThreadPage>('/conversations/' + id + '/messages' + query({ before, q: this.activeQuery }));
      if (this.conversationId() === id) {
        const log = this.log()?.nativeElement;
        const height = log?.scrollHeight ?? 0;
        const top = log?.scrollTop ?? 0;
        this.messages.update(items => this.mergeMessages(result.items, items));
        this.pagination.set(result.nextCursor);
        requestAnimationFrame(() => {
          if (log && this.conversationId() === id) log.scrollTop = top + log.scrollHeight - height;
        });
      }
    });
  }

  async pin(item: Conversation) {
    await this.run(async () => {
      await this.api.put('/conversations/' + item.id + '/preferences', { pinned: !item.isPinned });
      await this.refreshLists();
    });
  }

  edit(message: Message) {
    this.editing.set(message);
    this.editText = message.body ?? '';
    this.actionFor.set(null);
  }

  async saveEdit() {
    const message = this.editing();
    if (!message || !this.editText.trim()) return;
    await this.run(async () => {
      try {
        await this.api.patch('/messages/' + message.id, {
          body: this.editText.trim(), quoteVersion: this.wallet()?.textPrice.version,
        });
      } finally { void this.refreshWallet(); }
      this.editing.set(null);
      this.editText = '';
      await this.refreshThread();
    });
  }

  private async refreshWallet() {
    const request = ++this.walletRequest;
    const owner = this.session.current()?.ownerId;
    try {
      const wallet = await this.api.get<ChatWallet>('/wallet');
      if (request === this.walletRequest && owner === this.session.current()?.ownerId)
        this.wallet.set(wallet?.textPrice ? wallet : null);
    } catch {
      if (request === this.walletRequest && owner === this.session.current()?.ownerId) this.wallet.set(null);
    }
  }

  async remove(message: Message) {
    await this.run(async () => {
      await this.api.delete('/messages/' + message.id);
      this.actionFor.set(null);
      await this.refreshThread();
    });
  }

  async reaction(message: Message, emoji: string) {
    await this.run(async () => {
      await this.api.post('/messages/' + message.id + '/reactions', { emoji });
      this.emojiFor.set(null);
      await this.refreshThread();
    });
  }

  async openCreate() {
    this.groupCreate.set(!this.groupCreate());
    if (this.groupCreate()) await this.run(() => this.loadFriends());
  }

  async createGroup() {
    await this.run(async () => {
      const item = await this.api.post<Conversation>('/groups', {
        title: this.groupName.trim(), memberIds: Object.keys(this.chosenFriends).filter(id => this.chosenFriends[id]),
        useSystemDefault: this.groupHours === 'default',
        retentionHours: this.groupHours && this.groupHours !== 'default' ? Number(this.groupHours) : null,
      });
      this.groupName = '';
      this.groupHours = 'default';
      this.chosenFriends = {};
      this.groupCreate.set(false);
      await this.router.navigate(['/app/chats', item.id]);
    });
  }

  async openGroup() {
    this.groupPanel.set(!this.groupPanel());
    const current = this.current();
    this.retentionHours = String(current?.retentionHours ?? '');
    if (this.groupPanel() && current && this.isGroup(current)) {
      await this.run(async () => { await Promise.all([this.loadFriends(), this.loadMembers()]); });
    }
  }

  async groupInvite() {
    const id = this.conversationId();
    if (!id || !this.inviteId) return;
    await this.run(async () => {
      await this.api.post('/groups/' + id + '/invitations', { userId: this.inviteId });
      this.inviteId = '';
      this.feedback.set('Group invitation sent.');
    });
  }

  async changeRole(member: Member, role: string) {
    const id = this.conversationId();
    if (!id) return;
    await this.run(async () => {
      await this.api.patch('/groups/' + id + '/members/' + member.user.id, { role });
      await this.loadMembers();
    });
  }

  async removeMember(member: Member) {
    const id = this.conversationId();
    if (!id) return;
    await this.run(async () => {
      await this.api.delete('/groups/' + id + '/members/' + member.user.id);
      if (member.user.id === this.session.current()?.ownerId) await this.router.navigateByUrl('/app/groups');
      else await this.loadMembers();
    });
  }

  async setRetention() {
    const id = this.conversationId();
    if (!id) return;
    await this.run(async () => {
      await this.api.put('/conversations/' + id + '/retention', { retentionHours: this.retentionHours ? Number(this.retentionHours) : null });
      this.feedback.set('Retention updated for future messages.');
      await this.refreshLists();
    });
  }

  private select(id: string | null) {
    this.stopTyping();
    this.problem.set('');
    this.conversationId.set(id);
    this.showConversations.set(!id);
    this.findOpen.set(false);
    this.awayFromLatest.set(false);
    this.messages.set([]);
    this.highlighted.set(new Set());
    this.pagination.set(null);
    this.reply.set(null);
    this.editing.set(null);
    this.actionFor.set(null);
    this.emojiFor.set(null);
    this.typing.set(false);
    this.groupPanel.set(false);
    this.threadQuery = this.activeQuery = '';
    this.draft = id ? this.memory.drafts.get(id) ?? '' : '';
    this.loadingThread.set(!!id);
    this.members.set([]);
    if (id) void this.refreshThread({ markRead: true, scroll: true })
      .catch(error => { if (this.conversationId() === id) this.problem.set(errorMessage(error)); })
      .finally(() => { if (this.conversationId() === id) this.loadingThread.set(false); });
  }

  private async refreshLists(useWarm = false) {
    const sequence = ++this.listVersion;
    try {
      const list = await this.preload.read(useWarm);
      if (sequence !== this.listVersion) return;
      this.historyRestricted.set(false);
      this.conversations.set(list);
    } catch (error) {
      if (sequence === this.listVersion && error instanceof HttpErrorResponse && error.status === 403) this.restrictHistory();
      throw error;
    }
  }

  private async refreshThread(options: { markRead?: boolean; scroll?: boolean } = {}) {
    const id = this.conversationId();
    const term = this.activeQuery;
    if (!id) return;
    const sequence = ++this.requestVersion;
    let page: ThreadPage;
    try {
      page = await this.api.get<ThreadPage>('/conversations/' + id + '/messages' + query({ q: term }));
    } catch (error) {
      if (sequence === this.requestVersion && this.conversationId() === id && error instanceof HttpErrorResponse) {
        if (error.status === 403) this.restrictHistory();
        if (error.status === 404) {
          this.clearThread();
          this.conversations.update(items => items.filter(item => item.id !== id));
          this.memory.drafts.delete(id);
          this.memory.pending.update(items => items.filter(item => item.conversationId !== id));
        }
      }
      throw error;
    }
    if (this.conversationId() !== id || term !== this.activeQuery || sequence !== this.requestVersion) return;
    const hadItems = this.messages().length > 0;
    const log = this.log()?.nativeElement;
    const nearLatest = !!log && log.scrollHeight - log.scrollTop - log.clientHeight < 80;
    this.messages.update(previous => this.mergeMessages(previous, page.items));
    if (!hadItems) this.pagination.set(page.nextCursor);
    for (const message of page.items) this.memory.remove(message.clientOperationId);
    const unread = page.items.filter(message => message.isUnread && !message.deletedAt);
    if (!term && unread.length) this.highlighted.update(previous => new Set([...previous, ...unread.map(message => message.id)]));
    if (!term && (options.scroll || !hadItems || (nearLatest && (options.markRead || unread.length)))) this.scrollToLatest();
  }

  private async acknowledgeVisible() {
    const id = this.conversationId();
    if (!id || this.readingConversation === id || this.activeQuery || document.visibilityState === 'hidden') return;
    const through = this.messages().filter(message => message.isUnread && !message.deletedAt).at(-1);
    if (!through) return;
    this.readingConversation = id;
    try {
      await this.api.post('/conversations/' + id + '/read', { throughMessageId: through.id });
      if (this.conversationId() === id) {
        this.messages.update(items => items.map(message => message.isUnread && message.createdAt <= through.createdAt
          ? { ...message, isUnread: false } : message));
      }
      await Promise.allSettled([this.refreshLists(), this.realtime.refreshUnreadChats()]);
    } catch { /* The next visible update can retry the read receipt. */ }
    finally { if (this.readingConversation === id) this.readingConversation = null; }
  }

  private mergeMessages(previous: Message[], incoming: Message[]) {
    const byId = new Map(previous.map(item => [item.id, item]));
    for (const item of incoming) byId.set(item.id, item);
    return [...byId.values()].sort((a, b) => a.createdAt.localeCompare(b.createdAt) || a.id.localeCompare(b.id));
  }

  private restrictHistory() {
    this.historyRestricted.set(true);
    this.conversations.set([]);
    this.clearThread();
    this.memory.drafts.clear();
    this.memory.pending.set([]);
  }

  private clearThread() {
    this.stopTyping();
    this.messages.set([]);
    this.highlighted.set(new Set());
    this.pagination.set(null);
    this.members.set([]);
    this.reply.set(null);
    this.editing.set(null);
    this.draft = this.editText = '';
  }

  private stopTyping() {
    clearTimeout(this.typingTimer);
    const id = this.conversationId();
    if (id && this.typingActive) void this.realtime.invoke('SetTyping', id, false);
    this.typingActive = false;
  }

  private scrollToLatest() {
    const id = this.conversationId();
    requestAnimationFrame(() => {
      if (id !== this.conversationId() || this.showConversations()) return;
      const log = this.log()?.nativeElement;
      if (!log) return;
      log.scrollTop = log.scrollHeight;
      this.messageScrolled();
    });
  }

  private async loadFriends() {
    this.friends.set((await this.api.get<Friends>('/friends')).friends);
  }

  private async loadMembers() {
    const id = this.conversationId();
    if (id) this.members.set(await this.api.get<Member[]>('/groups/' + id + '/members'));
  }

  private async run(fn: () => Promise<void>) {
    if (this.busy()) return;
    this.busy.set(true);
    this.feedback.set('');
    this.problem.set('');
    try { await fn(); }
    catch (error) { this.problem.set(errorMessage(error)); }
    finally { this.busy.set(false); }
  }
}
