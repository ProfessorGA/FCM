import { DatePipe, DecimalPipe } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Api, errorMessage, query, SessionStore } from './core';

interface WalletSummary {
  balance: number;
  unlimited: boolean;
  rewardLevel?: number;
  rewardAmount?: number;
  claimedToday?: boolean;
  nextDayAt?: string;
}

interface LedgerEntry { id: string; kind: string; delta: number; afterBalance: number; createdAt: string }
interface CoinRequest {
  id: string; amount: number; status: string; friendName: string | null;
  incoming: boolean; expiresAt: string;
}
interface Friend { id: string; displayName: string; username: string }
interface Page<T> { items: T[]; nextCursor: string | null }

const labels: Record<string, string> = {
  'joining-bonus': 'Joining bonus', 'daily-reward': 'Daily reward',
  'transfer-out': 'Coins sent', 'transfer-fee': 'Transfer fee', 'transfer-in': 'Coins received',
  message: 'Chat message', 'message-free': 'Free short message', 'message-waived': 'Chat message covered by unlimited access',
  'message-edit': 'Message expansion', 'message-edit-waived': 'Message expansion covered by unlimited access',
  'game-entry': 'Game entry', 'game-entry-waived': 'Game entry covered by unlimited access',
  'challenge-reward': 'Daily challenge reward', 'shop-purchase': 'Cosmetic purchase',
  'admin-adjustment': 'Balance adjustment', 'admin-enable-unlimited': 'Unlimited access enabled',
  'admin-revoke-unlimited': 'Unlimited access removed', canceled: 'Canceled', pending: 'Pending',
  accepted: 'Accepted', rejected: 'Declined', expired: 'Expired',
};

@Component({
  selector: 'fcm-wallet',
  imports: [DatePipe, DecimalPipe, FormsModule],
  templateUrl: './wallet.html',
  styleUrl: './wallet.css',
})
export class WalletPage {
  private readonly api = inject(Api);
  private readonly session = inject(SessionStore);
  readonly demo = computed(() => this.session.current()?.mode === 'demo');
  readonly wallet = signal<WalletSummary | null>(null);
  readonly ledger = signal<LedgerEntry[]>([]);
  readonly requests = signal<CoinRequest[]>([]);
  readonly friends = signal<Friend[]>([]);
  readonly ledgerCursor = signal<string | null>(null);
  readonly requestCursor = signal<string | null>(null);
  readonly error = signal('');
  readonly feedback = signal('');
  readonly busy = signal(false);
  readonly labels = labels;
  amount: number | null = null;
  friendId = '';
  action: 'send' | 'request' = 'send';
  confirm = false;
  private operation: { signature: string; id: string } | null = null;

  constructor() { void this.refresh(); }

  async refresh() {
    await this.run(async () => {
      this.wallet.set(await this.api.get<WalletSummary>('/wallet'));
      if (this.demo()) return;
      const [friends] = await Promise.all([
        this.api.get<{ friends: Friend[] }>('/friends'),
        this.loadLedger(),
        this.loadRequests(),
      ]);
      this.friends.set(friends.friends);
    });
  }

  async claim() {
    await this.run(async () => {
      const result = await this.api.post<WalletSummary>('/wallet/claim');
      this.wallet.set(result);
      this.feedback.set('Your daily reward has been claimed.');
      await this.loadLedger();
    });
  }

  async submit() {
    if (!this.friendId || !this.amount || this.amount < 1 || this.amount > 1_000_000 || !Number.isInteger(this.amount)) return;
    if (this.action === 'send' && !this.confirm) {
      this.confirm = true;
      return;
    }
    await this.run(async () => {
      const signature = JSON.stringify([this.action, this.amount, this.friendId]);
      if (this.operation?.signature !== signature) this.operation = { signature, id: crypto.randomUUID() };
      const send = this.action === 'send';
      await this.api.post('/wallet/' + (send ? 'transfers' : 'requests'), {
        amount: this.amount, friendId: this.friendId, operationId: this.operation.id,
      });
      this.amount = null;
      this.operation = null;
      this.confirm = false;
      this.feedback.set(send ? 'Coins sent.' : 'Coin request sent.');
      if (send) {
        this.wallet.set(await this.api.get<WalletSummary>('/wallet'));
        await this.loadLedger();
      } else await this.loadRequests();
    });
  }

  async respond(request: CoinRequest, action: string) {
    await this.run(async () => {
      await this.api.post('/wallet/requests/' + request.id + '/response', { action });
      this.feedback.set('Coin request updated.');
      await this.loadRequests();
      if (action === 'accept') {
        this.wallet.set(await this.api.get<WalletSummary>('/wallet'));
        await this.loadLedger();
      }
    });
  }

  moreEntries() { return this.run(() => this.loadLedger(this.ledgerCursor())); }
  moreRequests() { return this.run(() => this.loadRequests(this.requestCursor())); }

  private async loadLedger(cursor?: string | null) {
    const page = await this.api.get<Page<LedgerEntry>>('/wallet/ledger' + query({ before: cursor }));
    this.ledger.update(current => cursor ? [...current, ...page.items] : page.items);
    this.ledgerCursor.set(page.nextCursor);
  }

  private async loadRequests(cursor?: string | null) {
    const page = await this.api.get<Page<CoinRequest>>('/wallet/requests' + query({ before: cursor }));
    this.requests.update(current => cursor ? [...current, ...page.items] : page.items);
    this.requestCursor.set(page.nextCursor);
  }

  private async run(work: () => Promise<void>) {
    if (this.busy()) return;
    this.error.set('');
    this.feedback.set('');
    this.busy.set(true);
    try { await work(); }
    catch (error) { this.error.set(errorMessage(error)); }
    finally { this.busy.set(false); }
  }
}
