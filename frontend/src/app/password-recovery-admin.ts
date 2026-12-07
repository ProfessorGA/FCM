import { DatePipe } from '@angular/common';
import { Component, computed, DestroyRef, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Api, errorMessage, query, SessionStore } from './core';
import { RecoveryMessages, RecoveryThread } from './recovery-messages';

interface RequestList {
  items: { id: string; username: string; updatedAt: string }[];
  nextCursor: string | null;
}

interface AdminThread {
  thread: RecoveryThread;
  account: { id: string; status: string } | null;
  temporaryExpiresAt: string | null;
}

interface SavedContact {
  fullName: string | null;
  email: string | null;
  phone: string | null;
  reviewVersion: string;
}

interface TemporaryPassword {
  temporaryPassword: string;
  expiresAt: string;
}

const route = '/admin/password-recovery';

@Component({
  selector: 'fcm-password-recovery-admin',
  imports: [DatePipe, FormsModule, RecoveryMessages],
  templateUrl: './password-recovery-admin.html',
  styleUrl: './password-recovery-admin.css',
})
export class PasswordRecoveryAdmin {
  private readonly api = inject(Api);
  private readonly session = inject(SessionStore);
  private threadRevision = 0;
  private expiryTimer?: ReturnType<typeof setTimeout>;
  readonly inbox = signal<RequestList>({ items: [], nextCursor: null });
  readonly selected = signal<AdminThread | null>(null);
  readonly selectedId = computed(() => this.selected()?.thread.id ?? '');
  readonly contact = signal<SavedContact | null>(null);
  readonly issued = signal<TemporaryPassword | null>(null);
  readonly closed = signal(false);
  readonly busy = signal(false);
  readonly problem = signal('');
  readonly copied = signal(false);
  message = '';
  channel: 'phone' | 'email' | '' = '';
  verified = false;

  constructor() {
    void this.refresh();
    const timer = setInterval(() => {
      if (this.busy() || document.visibilityState !== 'visible') return;
      if (this.selected()) void this.refreshThread(true);
      else if (!this.inbox().nextCursor) void this.loadList().catch(() => undefined);
    }, 12000);
    inject(DestroyRef).onDestroy(() => { clearInterval(timer); clearTimeout(this.expiryTimer); this.threadRevision++; });
  }

  canIssue() { return this.session.current()?.permissions.includes('users.password-recover') === true; }

  async refresh() {
    await this.run(async () => {
      await this.loadList();
      await this.refreshThread();
    });
  }

  async showClosed(value: boolean) {
    this.closed.set(value);
    this.clearSelection();
    await this.run(() => this.loadList());
  }

  async more() {
    const cursor = this.inbox().nextCursor;
    if (cursor) await this.run(() => this.loadList(cursor));
  }

  async select(id: string) {
    if (this.busy()) return;
    this.clearSelection();
    await this.run(async () => this.selected.set(await this.api.get<AdminThread>(route + '/' + id)));
  }

  async reply() {
    const current = this.selected();
    const message = this.message.trim();
    if (!current || !message) return;
    await this.run(async () => {
      const thread = await this.api.post<RecoveryThread>(route + '/' + current.thread.id + '/messages', { message });
      this.selected.set({ ...current, thread });
      this.message = '';
      await this.loadList();
    });
  }

  async loadContact() {
    const account = this.selected()?.account;
    if (!account || !this.canIssue()) return;
    this.contact.set(null);
    this.verified = false;
    this.channel = '';
    await this.run(async () => {
      const details = await this.api.get<SavedContact>('/admin/users/' + account.id + '/contact-review');
      this.contact.set(details);
      this.channel = details.phone ? 'phone' : details.email ? 'email' : '';
    });
  }

  async issue() {
    const id = this.selected()?.thread.id;
    const contact = this.contact();
    if (!id || !contact || !this.verified || !this.channel || !this.canIssue()) return;
    this.dismissPassword();
    await this.run(async () => {
      const result = await this.api.post<TemporaryPassword>(route + '/' + id + '/temporary-password', {
        verifiedOwnership: this.verified, channel: this.channel, reviewVersion: contact.reviewVersion,
      });
      this.issued.set(result);
      this.verified = false;
      this.expiryTimer = setTimeout(() => this.dismissPassword(), Math.max(0, Date.parse(result.expiresAt) - Date.now()));
      await this.refreshThread();
    });
  }

  async copyPassword() {
    const password = this.issued()?.temporaryPassword;
    if (!password) return;
    try {
      await navigator.clipboard.writeText(password);
      this.copied.set(true);
    } catch { this.problem.set('Select the temporary password and copy it manually.'); }
  }

  dismissPassword() {
    clearTimeout(this.expiryTimer);
    this.issued.set(null);
    this.copied.set(false);
  }

  async closeRequest() {
    const id = this.selected()?.thread.id;
    if (!id) return;
    await this.run(async () => {
      await this.api.post(route + '/' + id + '/close');
      this.clearSelection();
      await this.loadList();
    });
  }

  private async refreshThread(quiet = false) {
    const id = this.selected()?.thread.id;
    if (!id) return;
    const revision = ++this.threadRevision;
    try {
      const current = await this.api.get<AdminThread>(route + '/' + id);
      if (revision === this.threadRevision) this.selected.set(current);
    } catch (error) {
      if (!quiet) throw error;
    }
  }

  private async loadList(before?: string) {
    const page = await this.api.get<RequestList>(route + query({ before, closed: this.closed() ? 'true' : undefined }));
    if (before) this.inbox.update(previous => {
      const known = new Set(previous.items.map(row => row.id));
      return { items: [...previous.items, ...page.items.filter(row => !known.has(row.id))], nextCursor: page.nextCursor };
    });
    else this.inbox.set(page);
  }

  private clearSelection() {
    this.threadRevision++;
    this.selected.set(null);
    this.contact.set(null);
    this.dismissPassword();
    this.message = '';
    this.verified = false;
    this.channel = '';
  }

  private async run(action: () => Promise<void>) {
    if (this.busy()) return;
    this.threadRevision++;
    this.busy.set(true);
    this.problem.set('');
    try { await action(); }
    catch (error) { this.problem.set(errorMessage(error, 'Could not update the recovery inbox.')); }
    finally { this.busy.set(false); }
  }
}
