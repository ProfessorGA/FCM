import { DatePipe, DecimalPipe } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Api, errorMessage, query } from './core';

interface Summary {
  balance: number; ledgerNet: number; issued: number; spent: number; burned: number; transferred: number;
  pendingRequests: number; mismatchedWallets: number; reconciled: boolean;
}
interface User { id: string; username: string; displayName: string; status: string }
interface Entry {
  id: string; kind: string; actorId: string | null; reason: string | null; createdAt: string; delta: number;
  beforeBalance: number; afterBalance: number; beforeUnlimited: boolean | null; afterUnlimited: boolean | null;
}
interface AccountWallet {
  account: Omit<User, 'id'>; wallet: { balance: number; unlimited: boolean }; items: Entry[]; nextCursor: string | null;
}
interface Price {
  id: string; feature: string; coins: number; effectiveAt: string; createdAt: string | null; actorId: string; reason: string | null;
}
interface Pricing { current: Array<{ feature: string; coins: number }>; history: Price[] }

@Component({
  selector: 'fcm-wallet-admin',
  imports: [DatePipe, DecimalPipe, FormsModule],
  templateUrl: './wallet-admin.html',
  styleUrl: './wallet.css',
})
export class WalletAdminPage {
  private readonly api = inject(Api);
  private readonly base = '/super-admin/wallet';
  readonly summary = signal<Summary | null>(null);
  readonly pricing = signal<Pricing | null>(null);
  readonly users = signal<User[]>([]);
  readonly selected = signal<User | null>(null);
  readonly detail = signal<AccountWallet | null>(null);
  readonly busy = signal(false);
  readonly error = signal('');
  readonly feedback = signal('');
  username = '';
  adjustment = 'grant';
  amount: number | null = null;
  reason = '';
  feature = 'text';
  priceCoins: number | null = null;
  effective = '';
  priceReason = '';
  private operations = new Map<string, string>();

  constructor() { void this.reload(); }

  async reload() {
    await this.run(async () => {
      await Promise.all([this.loadSummary(), this.loadPricing()]);
    });
  }

  async search() {
    const q = this.username.trim();
    if (!q) return;
    await this.run(async () => {
      const result = await this.api.get<{ items: User[] }>('/admin/users' + query({ q }));
      this.users.set(result.items.filter(user => user.status !== 'erased'));
    });
  }

  async choose(user: User) {
    await this.run(async () => {
      this.selected.set(user);
      this.detail.set(null);
      await this.loadWallet(user.id);
    });
  }

  async more() {
    const user = this.selected();
    const cursor = this.detail()?.nextCursor;
    if (!user || !cursor) return;
    await this.run(() => this.loadWallet(user.id, cursor));
  }

  async adjust() {
    const user = this.selected();
    if (!user || this.detail()?.account.status !== 'approved' || !this.reason.trim()) return;
    const unlimited = this.adjustment === 'enable' ? true : this.adjustment === 'revoke' ? false : null;
    const amount = this.amount ?? 0;
    if (unlimited === null && (!Number.isInteger(amount) || amount < 1 || amount > 1_000_000)) return;
    const delta = unlimited !== null ? 0 : amount * (this.adjustment === 'deduct' ? -1 : 1);
    const reason = this.reason.trim();
    const signature = JSON.stringify(['adjust', user.id, delta, unlimited, reason]);
    await this.run(async () => {
      await this.api.post(this.base + '/' + user.id + '/adjust', {
        operationId: this.operationId(signature), delta, unlimited, reason,
      });
      this.operations.delete(signature);
      this.amount = null;
      this.reason = '';
      this.feedback.set('Wallet adjustment saved.');
      await Promise.all([this.loadWallet(user.id), this.loadSummary()]);
    });
  }

  async schedule() {
    if (this.priceCoins === null || !Number.isInteger(this.priceCoins) || this.priceCoins < 0 ||
        this.priceCoins > 1_000_000 || !this.priceReason.trim()) return;
    const effectiveAt = this.effective ? new Date(this.effective).toISOString() : null;
    const input = { feature: this.feature, coins: this.priceCoins, effectiveAt, reason: this.priceReason.trim() };
    const signature = JSON.stringify(input);
    await this.run(async () => {
      await this.api.post(this.base + '/prices', { ...input, operationId: this.operationId(signature) });
      this.operations.delete(signature);
      this.priceCoins = null;
      this.priceReason = this.effective = '';
      this.feedback.set('Price version saved.');
      await this.loadPricing();
    });
  }

  private operationId(signature: string) {
    const id = this.operations.get(signature) ?? crypto.randomUUID();
    this.operations.set(signature, id);
    return id;
  }

  private async loadSummary() { this.summary.set(await this.api.get<Summary>(this.base + '/analytics')); }
  private async loadPricing() { this.pricing.set(await this.api.get<Pricing>(this.base + '/prices')); }

  private async loadWallet(id: string, before?: string) {
    const page = await this.api.get<AccountWallet>(this.base + '/' + id + query({ before }));
    const items = before ? [...this.detail()!.items, ...page.items] : page.items;
    this.detail.set({ ...page, items });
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
