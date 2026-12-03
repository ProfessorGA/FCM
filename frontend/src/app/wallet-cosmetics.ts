import { Component, Injectable, computed, effect, inject, input, signal } from '@angular/core';
import { Api, SessionStore } from './core';

@Component({
  selector: 'fcm-avatar-frame',
  template: `<span class="avatar frame" [attr.data-frame]="frame()">{{name().slice(0, 1).toUpperCase() || 'F'}}</span>`,
  styles: `
    .frame[data-frame='tide'] {
      outline: 2px solid #32ccbd;
      box-shadow: inset 0 0 0 2px #074a59, 0 0 0 5px #166c70;
    }
    .frame[data-frame='sunrise'] {
      outline: 2px solid #faad67;
      box-shadow: inset 0 0 0 2px #6e3542, 0 0 0 5px #af5b59;
    }
    .frame[data-frame='signal'] {
      outline: 2px solid #b194ff;
      box-shadow: inset 0 0 0 2px #473076, 0 0 0 5px #6857b3;
    }
  `,
})
export class AvatarFrame {
  readonly frame = input<string | null>(null);
  readonly name = input('');
}

@Injectable({ providedIn: 'root' })
export class WalletCosmetics {
  private readonly api = inject(Api);
  private readonly session = inject(SessionStore);
  private readonly ownedFrame = signal<{ owner: string; itemId: string | null } | null>(null);
  readonly owner = computed(() => {
    const session = this.session.current();
    return session?.mode === 'main' && session.status === 'approved' ? session.ownerId : null;
  });
  readonly frame = computed(() => {
    const equipped = this.ownedFrame();
    return equipped?.owner === this.owner() ? equipped.itemId : null;
  });
  private requestVersion = 0;

  constructor() {
    effect(() => {
      const owner = this.owner();
      const version = ++this.requestVersion;
      this.ownedFrame.set(null);
      if (owner) void this.load(owner, version);
    });
  }

  accept(owner: string, itemId: string | null) {
    if (owner !== this.owner()) return;
    this.requestVersion++;
    this.ownedFrame.set({ owner, itemId });
  }

  private async load(owner: string, version: number) {
    try {
      const frame = await this.api.get<{ itemId: string | null }>('/wallet/shop/frame');
      if (version === this.requestVersion && owner === this.owner())
        this.ownedFrame.set({ owner, itemId: frame.itemId });
    } catch { /* Default frame remains usable if cosmetic preferences are unavailable. */ }
  }
}
