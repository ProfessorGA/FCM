import { Component, computed, input } from '@angular/core';
import type { PresenceState } from './realtime';

@Component({
  selector: 'fcm-presence-badge',
  template: `<span class="presence" [class]="state() || 'offline'"><span class="dot" aria-hidden="true"></span>{{label()}}</span>`,
  styles: `
    .presence { display: inline-flex; align-items: center; gap: 5px; font-size: .78em; color: var(--muted); }
    .dot { display: inline-block; width: .55rem; height: .55rem; border-radius: 50%; background: #8992a0; }
    .active .dot { background: #51bd78; }
    .idle .dot { background: #e0b858; }
    .unavailable .dot { background: #ee747d; }
  `,
})
export class PresenceBadge {
  readonly state = input<PresenceState | undefined>();
  readonly label = computed(() => ({
    active: 'Active', idle: 'Idle', offline: 'Away or offline', unavailable: 'Unavailable',
  })[this.state() ?? 'offline']);
}
