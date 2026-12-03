import { DatePipe, DecimalPipe } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, errorMessage, query, SessionStore } from './core';

interface Ticket {
  id: string;
  subject: string | null;
  category: string;
  priority: string;
  status: string;
  createdAt: string;
  updatedAt: string;
  resolvedAt: string | null;
  unread: boolean;
  version: string;
}

interface Message { id: string; fromStaff: boolean; body: string; createdAt: string }
interface TicketPage { items: Ticket[]; nextCursor: string | null }
interface Thread {
  ticket: Ticket;
  ownerId: string | null;
  messages: Message[];
  nextCursor: string | null;
  feedback: { rating: number; comment: string | null; createdAt: string } | null;
}
interface Metrics {
  since: string;
  counts: { status: string; count: number }[];
  meanResponseMinutes: number | null;
  meanRating: number | null;
}
interface Operation { input: string; id: string }

@Component({
  selector: 'fcm-support-portal',
  imports: [DatePipe, DecimalPipe, FormsModule, RouterLink],
  templateUrl: './support-portal.html',
  styleUrl: './support-portal.css',
})
export class SupportPortal {
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  readonly session = inject(SessionStore);
  readonly staff = this.route.snapshot.data['staff'] === true;
  readonly standalone = this.route.snapshot.routeConfig?.path === 'account/support';
  readonly canRead = computed(() => !this.staff || this.session.current()?.mode === 'super');
  readonly categories = [
    { value: 'account', label: 'Account or approval' }, { value: 'bug', label: 'Bug' },
    { value: 'feature', label: 'Feature request' }, { value: 'technical', label: 'Technical help' },
    { value: 'report', label: 'Report' }, { value: 'coins', label: 'Coins' }, { value: 'general', label: 'General' },
  ];
  readonly priorities = [
    { value: 'normal', label: 'Normal' }, { value: 'high', label: 'High' }, { value: 'urgent', label: 'Urgent' },
  ];
  readonly statuses = [
    { value: 'open', label: 'Open' }, { value: 'waiting-for-user', label: 'Waiting for user' },
    { value: 'resolved', label: 'Resolved' },
  ];
  readonly list = signal<Ticket[]>([]);
  readonly cursor = signal<string | null>(null);
  readonly selected = signal<Thread | null>(null);
  readonly metrics = signal<Metrics | null>(null);
  readonly busy = signal(false);
  readonly problem = signal('');
  readonly confirmation = signal('');
  readonly composing = signal(false);
  readonly draft = { subject: '', body: '', category: 'account', priority: 'normal' };
  readonly filters = { status: '', category: '', priority: '' };
  reply = '';
  reason = '';
  rating = 0;
  feedbackComment = '';
  private createOperation?: Operation;
  private replyOperation?: Operation;

  constructor() {
    void this.run(async () => {
      await this.loadList();
      if (this.staff) await this.loadMetrics();
      const linked = this.route.snapshot.queryParamMap.get('ticket');
      if (linked && /^[da-f]{8}(?:-[da-f]{4}){3}-[da-f]{12}$/i.test(linked) && this.canRead()) {
        await this.loadThread(linked);
      }
    });
  }

  categoryLabel(value: string) { return this.categories.find(item => item.value === value)?.label ?? value; }
  statusLabel(value: string) { return this.statuses.find(item => item.value === value)?.label ?? value; }
  priorityLabel(value: string) { return this.priorities.find(item => item.value === value)?.label ?? value; }
  statusCount(data: Metrics, status: string) { return data.counts.find(item => item.status === status)?.count ?? 0; }

  refresh(more = false) {
    return this.run(async () => {
      await this.loadList(more ? this.cursor() : null);
      if (!more && this.staff) await this.loadMetrics();
      const active = this.selected();
      if (!more && active && this.canRead()) await this.loadThread(active.ticket.id);
    });
  }

  open(id: string) {
    if (!this.canRead()) return;
    return this.run(async () => {
      this.reply = this.reason = this.feedbackComment = '';
      this.rating = 0;
      this.replyOperation = undefined;
      await this.loadThread(id);
      this.composing.set(false);
      await this.router.navigate([], { relativeTo: this.route, queryParams: { ticket: id }, replaceUrl: true });
    });
  }

  closeThread() {
    this.selected.set(null);
    void this.router.navigate([], { relativeTo: this.route, queryParams: { ticket: null }, replaceUrl: true });
  }

  async create() {
    if (this.staff || this.draft.subject.trim().length < 3 || !this.draft.body.trim()) return;
    await this.run(async () => {
      const content = { ...this.draft, subject: this.draft.subject.trim(), body: this.draft.body.trim() };
      this.createOperation = this.operation(this.createOperation, JSON.stringify(content));
      const created = await this.api.post<Ticket>('/support/tickets', { ...content, clientOperationId: this.createOperation.id });
      this.composing.set(false);
      this.draft.subject = this.draft.body = '';
      this.createOperation = undefined;
      this.confirmation.set('Support ticket opened.');
      this.list.update(items => [created, ...items.filter(item => item.id !== created.id)]);
      await this.loadThread(created.id);
      await this.router.navigate([], { relativeTo: this.route, queryParams: { ticket: created.id }, replaceUrl: true });
    });
  }

  older() {
    const active = this.selected();
    if (!active?.nextCursor) return;
    return this.run(() => this.loadThread(active.ticket.id, active.nextCursor));
  }

  async sendReply() {
    const active = this.selected();
    const body = this.reply.trim();
    if (!active || !body || !this.canRead()) return;
    await this.run(async () => {
      const id = active.ticket.id;
      this.replyOperation = this.operation(this.replyOperation, body);
      await this.api.post(this.threadPath(id) + '/messages', { body, clientOperationId: this.replyOperation.id });
      this.reply = '';
      this.replyOperation = undefined;
      await this.updated(id, 'Reply sent.');
    });
  }

  async resolve() {
    const active = this.selected();
    if (!active || !this.staff || !this.canRead() || this.reason.trim().length < 5) return;
    await this.run(async () => {
      await this.api.post(this.threadPath(active.ticket.id) + '/resolve', {
        version: active.ticket.version, reason: this.reason.trim(),
      });
      this.reason = '';
      await this.updated(active.ticket.id, 'Ticket resolved.');
    });
  }

  async reopen() {
    const active = this.selected();
    if (!active || this.staff) return;
    await this.run(async () => {
      await this.api.post(this.threadPath(active.ticket.id) + '/reopen', { version: active.ticket.version });
      await this.updated(active.ticket.id, 'Ticket reopened.');
    });
  }

  async rate() {
    const active = this.selected();
    if (!active || this.staff || !this.rating) return;
    await this.run(async () => {
      await this.api.post(this.threadPath(active.ticket.id) + '/feedback', {
        version: active.ticket.version, rating: this.rating, comment: this.feedbackComment.trim(),
      });
      this.rating = 0;
      this.feedbackComment = '';
      await this.updated(active.ticket.id, 'Feedback saved.');
    });
  }

  private async updated(id: string, message: string) {
    this.confirmation.set(message);
    await this.loadThread(id);
    await this.loadList();
    if (this.staff) await this.loadMetrics();
  }

  private operation(previous: Operation | undefined, input: string): Operation {
    return previous?.input === input ? previous : { input, id: crypto.randomUUID() };
  }

  private threadPath(id: string): string {
    return (this.staff ? '/super-admin/tickets/' : '/support/tickets/') + id;
  }

  private async loadThread(id: string, before: string | null = null) {
    const path = this.threadPath(id);
    const thread = this.staff
      ? await this.api.post<Thread>(path + '/read', { before })
      : await this.api.get<Thread>(path + query({ before }));
    const messages = thread.messages.slice().reverse();
    const previous = before ? this.selected()?.messages ?? [] : [];
    this.selected.set({ ...thread, messages: [...messages, ...previous] });
    if (!before && !this.staff && thread.ticket.unread) {
      try {
        await this.api.post(path + '/mark-read', { version: thread.ticket.version });
        this.list.update(items => items.map(item => item.id === id ? { ...item, unread: false } : item));
      } catch {
        // Keep the unread badge when a newer reply or connection loss prevents marking this version read.
      }
    }
  }

  private async loadList(before: string | null = null) {
    const path = this.staff ? '/admin/tickets' : '/support/tickets';
    const page = await this.api.get<TicketPage>(path + query({ before, ...(this.staff ? this.filters : {}) }));
    this.list.update(prior => {
      if (!before) return page.items;
      const seen = new Set(prior.map(item => item.id));
      return [...prior, ...page.items.filter(item => !seen.has(item.id))];
    });
    this.cursor.set(page.nextCursor);
  }

  private async loadMetrics() {
    this.metrics.set(await this.api.get<Metrics>('/admin/tickets/metrics'));
  }

  private async run(action: () => Promise<void>) {
    if (this.busy()) return;
    this.busy.set(true);
    this.problem.set('');
    this.confirmation.set('');
    try {
      await action();
    } catch (error) {
      this.problem.set(errorMessage(error, 'Support is unavailable. Please try again.'));
    } finally {
      this.busy.set(false);
    }
  }
}
