import { Component, inject, input, signal } from '@angular/core';
import { Api, errorMessage } from './core';

interface DeliveryTest { id: string; state: string }

const states: Record<string, string> = {
  queued: 'Queued for delivery',
  'provider-accepted': 'Push provider accepted the request. Browser display has not been confirmed.',
  'client-confirmed': 'The browser accepted the display request. Your device may still apply quiet mode.',
  'no-subscription': 'No registered browser subscription was available when the test ran.',
  skipped: 'The service skipped this delivery.',
  failed: 'The notification could not be delivered.',
  unclassified: 'An older delivery was processed without a recorded outcome.',
};

@Component({
  selector: 'fcm-push-diagnostics',
  template: `
    <section class="card stack-tight" aria-label="Notification diagnostics">
      <h2>Notification diagnostics</h2>
      <dl class="record-fields">
        <div><dt>Browser permission</dt><dd>{{permission}}</dd></div>
        <div><dt>This browser</dt><dd>{{!supported() ? 'Push unavailable' : subscribed() ? 'Subscribed' : 'Unsubscribed'}}</dd></div>
        <div><dt>FCM delivery</dt><dd>{{configured() ? 'Configured' : 'Unavailable'}}</dd></div>
      </dl>
      <p class="muted">On iPhone or iPad, open FCM from its installed Home Screen icon to enable push. You can always read updates in the notification center.</p>
      <div class="row">
        <button class="button" type="button" (click)="send()" [disabled]="busy() || !subscribed() || !configured()">Send test notification</button>
        @if (last()) { <button class="button button-quiet" type="button" [disabled]="busy()" (click)="check()">Check test status</button> }
      </div>
      @if (last(); as test) { <p role="status">{{labels[test.state] || 'Waiting for a recorded outcome.'}}</p> }
      @if (problem()) { <p class="notice error" role="alert">{{problem()}}</p> }
    </section>
  `,
})
export class PushDiagnostics {
  private readonly api = inject(Api);
  readonly supported = input(false);
  readonly subscribed = input(false);
  readonly configured = input(false);
  readonly last = signal<DeliveryTest | null>(null);
  readonly busy = signal(false);
  readonly problem = signal('');
  readonly labels = states;

  get permission() {
    if (typeof Notification === 'undefined') return 'Unavailable';
    return { granted: 'Granted', denied: 'Denied', default: 'Not requested' }[Notification.permission];
  }

  send() { return this.run(() => this.api.post<DeliveryTest>('/notifications/push/test')); }

  async check() {
    const current = this.last();
    if (current) await this.run(() => this.api.get<DeliveryTest>('/notifications/push/test/' + current.id));
  }

  private async run(action: () => Promise<DeliveryTest>) {
    if (this.busy()) return;
    this.busy.set(true);
    this.problem.set('');
    try { this.last.set(await action()); }
    catch (error) { this.problem.set(errorMessage(error, 'Could not check the notification.')); }
    finally { this.busy.set(false); }
  }
}

@Component({
  selector: 'fcm-push-health',
  template: `
    <section class="card stack-tight" aria-label="Push delivery summary">
      <h2>Browser notification delivery</h2>
      <p class="muted">Last 24 hours. Client confirmation records the browser display request, which can still be affected by device settings.</p>
      @for (item of counts(); track item.state) {
        <div class="row row-spaced"><span>{{item.state.replaceAll('-', ' ')}}</span><strong>{{item.count}}</strong></div>
      } @empty { <p class="muted">{{problem() ? 'Delivery reporting is unavailable.' : 'No observed delivery jobs in this period.'}}</p> }
    </section>
  `,
})
export class PushHealth {
  private readonly api = inject(Api);
  readonly counts = signal<{ state: string; count: number }[]>([]);
  readonly problem = signal(false);

  constructor() {
    void this.api.get<{ counts: { state: string; count: number }[] }>('/admin/notifications/delivery')
      .then(report => this.counts.set(report.counts ?? [])).catch(() => this.problem.set(true));
  }
}
