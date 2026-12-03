import { DecimalPipe } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, errorMessage, SessionStore } from './core';
import { AvatarFrame, WalletCosmetics } from './wallet-cosmetics';

interface Offer { id: string; name: string; coins: number; owned: boolean; equipped: boolean }
interface ShopView { balance: number; items: Offer[] }

@Component({
  selector: 'fcm-wallet-shop',
  imports: [DecimalPipe, RouterLink, AvatarFrame],
  templateUrl: './wallet-shop.html',
  styleUrl: './wallet.css',
})
export class WalletShopPage {
  private readonly api = inject(Api);
  private readonly cosmetics = inject(WalletCosmetics);
  private readonly session = inject(SessionStore);
  readonly name = computed(() => this.session.current()?.displayName ?? 'FCM');
  readonly shop = signal<ShopView | null>(null);
  readonly busy = signal(false);
  readonly error = signal('');
  readonly status = signal('');
  readonly confirmation = signal<string | null>(null);
  private request: { key: string; id: string } | null = null;

  constructor() { void this.refresh(); }

  refresh() { return this.run(() => this.load()); }

  async buy(item: Offer) {
    if (this.busy() || item.owned) return;
    if (this.confirmation() !== item.id) {
      this.confirmation.set(item.id);
      return;
    }
    await this.run(async () => {
      const key = item.id + '/' + item.coins;
      if (this.request?.key !== key) this.request = { key, id: crypto.randomUUID() };
      try {
        await this.api.post('/wallet/shop/purchases', {
          itemId: item.id, expectedCoins: item.coins, operationId: this.request.id,
        });
      } catch (error) {
        if (error instanceof HttpErrorResponse && error.status === 409) {
          this.confirmation.set(null);
          await this.load();
        }
        throw error;
      }
      this.confirmation.set(null);
      this.request = null;
      this.status.set(item.name + ' added to your inventory.');
      await this.load();
    });
  }

  async equip(item: Offer) {
    const owner = this.cosmetics.owner();
    if (!owner || !item.owned) return;
    await this.run(async () => {
      const result = await this.api.put<{ itemId: string | null }>('/wallet/shop/frame', {
        itemId: item.equipped ? null : item.id,
      });
      this.cosmetics.accept(owner, result.itemId);
      this.status.set(result.itemId ? item.name + ' equipped.' : 'Default frame restored.');
      await this.load();
    });
  }

  private async load() { this.shop.set(await this.api.get<ShopView>('/wallet/shop')); }

  private async run(work: () => Promise<void>) {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    this.status.set('');
    try { await work(); }
    catch (error) { this.error.set(errorMessage(error)); }
    finally { this.busy.set(false); }
  }
}
