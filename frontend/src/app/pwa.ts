import { inject, Injectable, signal } from '@angular/core';
import { SwPush } from '@angular/service-worker';
import { firstValueFrom, timeout } from 'rxjs';
import { Api } from './core';

interface InstallEvent extends Event {
  prompt(): Promise<void>;
}

export interface PushSettings {
  publicKey: string | null;
  categories: { friends: boolean; groups: boolean; messages?: boolean };
}

@Injectable({ providedIn: 'root' })
export class Pwa {
  private readonly api = inject(Api);
  private readonly push = inject(SwPush);
  readonly installEvent = signal<InstallEvent | null>(null);
  readonly supported = this.push.isEnabled && 'PushManager' in window && 'Notification' in window;

  constructor() {
    window.addEventListener('beforeinstallprompt', event => {
      event.preventDefault();
      this.installEvent.set(event as InstallEvent);
    });
    window.addEventListener('appinstalled', () => this.installEvent.set(null));
  }

  async install() {
    const event = this.installEvent();
    if (event) await event.prompt();
    this.installEvent.set(null);
  }

  settings() { return this.api.get<PushSettings>('/notifications/push'); }

  async isSubscribed() {
    return !!await this.getSubscription();
  }

  async subscribe(key: string) {
    const existing = await this.getSubscription();
    const subscription = existing ?? await this.push.requestSubscription({ serverPublicKey: key });
    try {
      await this.api.post('/notifications/push/subscriptions', subscription.toJSON());
    } catch (error) {
      if (!existing) await subscription.unsubscribe().catch(() => undefined);
      throw error;
    }
  }

  async unsubscribe() {
    const subscription = await this.getSubscription();
    if (!subscription) return;
    const endpoint = subscription.endpoint;
    try {
      await this.api.post('/notifications/push/unsubscribe', { endpoint });
    } finally {
      await subscription.unsubscribe();
    }
  }

  async saveCategories(categories: PushSettings['categories']) {
    await this.api.put('/notifications/push/categories', categories);
  }

  private async getSubscription() {
    if (!this.supported) return null;
    try { return await firstValueFrom(this.push.subscription.pipe(timeout(3500))); }
    catch { return null; }
  }
}
