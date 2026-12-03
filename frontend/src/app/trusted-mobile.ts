import { DatePipe } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { Api, errorMessage, SessionStore } from './core';
import { isInstalledApp } from './installed-app';

interface MobileTrust { expiresAt: string | null }

@Component({
  selector: 'fcm-trusted-mobile',
  imports: [DatePipe],
  template: `
    <section class="card stack-tight">
      <h2>Trusted sign-in for the installed app</h2>
      @if (installed) {
        <p class="muted">On your own phone, verify this device under Trusted devices and enable trusted sign-in. FCM can renew sessions for up to 30 days. Signing out or removing the device ends that access.</p>
        @if (trustedUntil(); as date) {
          <p role="status">Trusted until {{date | date:'medium'}}</p>
          <button class="button" type="button" [disabled]="busy()" (click)="change(false)">Turn off and sign out</button>
        } @else {
          <button class="button" type="button" [disabled]="busy()" (click)="change(true)">Enable trusted sign-in</button>
        }
        @if (problem()) { <p class="notice error" role="alert">{{problem()}}</p> }
      } @else {
        <p class="muted">Install FCM on your phone and open it from its Home Screen icon to enable trusted sign-in. Browser sessions use the duration you choose at sign-in.</p>
      }
    </section>
  `,
})
export class TrustedMobile {
  private readonly api = inject(Api);
  private readonly session = inject(SessionStore);
  readonly installed = isInstalledApp();
  readonly trustedUntil = signal<string | null>(null);
  readonly busy = signal(false);
  readonly problem = signal('');

  constructor() {
    if (this.installed) {
      this.busy.set(true);
      void this.api.get<MobileTrust>('/auth/trusted-mobile').then(result => this.trustedUntil.set(result.expiresAt))
        .catch(error => this.problem.set(errorMessage(error))).finally(() => this.busy.set(false));
    }
  }

  async change(enable: boolean) {
    if (this.busy() || !this.installed) return;
    this.busy.set(true);
    this.problem.set('');
    try {
      if (enable) this.trustedUntil.set((await this.api.post<MobileTrust>('/auth/trusted-mobile/enroll')).expiresAt);
      else await this.session.logout();
    } catch (error) { this.problem.set(errorMessage(error)); }
    finally { this.busy.set(false); }
  }
}
