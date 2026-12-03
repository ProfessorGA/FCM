import { Component, inject, input, signal } from '@angular/core';
import { Api, errorMessage, SignInLocation } from './core';

interface LocationPreferenceView { enabled: boolean; consented: boolean; canRecord: boolean }

@Component({
  selector: 'fcm-location-preference',
  template: `
    @if (preference(); as location) {
      @if (settings() || (location.enabled && !location.consented && location.canRecord && supported)) {
        <section class="card stack-tight" aria-label="Sign-in location">
          <h2>Sign-in location</h2>
          <p class="muted">Sharing helps you and authorized Super Admins review sign-ins. FCM stores the browser’s coordinates, reported accuracy and time for up to 30 days of review. Your browser controls precision and permission.</p>
          @if (settings()) {
            <p>Preference is {{location.enabled ? 'on' : 'off'}}. {{location.consented ? 'You have granted FCM consent.' : 'FCM is waiting for your consent.'}}</p>
          }
          <div class="row">
            @if (supported && (!location.enabled || !location.consented)) {
              <button type="button" class="button" (click)="save(true)" [disabled]="busy()">Allow location sharing</button>
            } @else if (settings() && supported && location.canRecord) {
              <button type="button" class="button" (click)="shareManually()" [disabled]="busy()">Share for this sign-in</button>
            }
            @if (location.enabled) {
              <button type="button" class="button button-quiet" (click)="save(false)" [disabled]="busy()">Turn off sharing</button>
            }
          </div>
          @if (settings() && !supported) { <p class="muted">This browser does not support location sharing.</p> }
          @if (feedback()) { <p class="muted" role="status">{{feedback()}}</p> }
          @if (error()) { <p class="notice error" role="alert">{{error()}}</p> }
        </section>
      }
    } @else if (settings() && error()) { <p class="notice error" role="alert">{{error()}}</p> }
  `,
})
export class LocationPreference {
  private readonly api = inject(Api);
  readonly settings = input(false);
  readonly preference = signal<LocationPreferenceView | null>(null);
  readonly supported = typeof navigator.geolocation?.getCurrentPosition === 'function';
  readonly busy = signal(false);
  readonly feedback = signal('');
  readonly error = signal('');

  constructor() { void this.load(true); }

  private async load(recordIfGranted = false) {
    try {
      const preference = await this.api.get<LocationPreferenceView>('/users/me/sign-in-location');
      this.preference.set(preference);
      if (recordIfGranted && preference.enabled && preference.consented && preference.canRecord && this.supported &&
          typeof navigator.permissions?.query === 'function') {
        const permission = await navigator.permissions.query({ name: 'geolocation' }).catch(() => null);
        if (permission?.state === 'granted') await this.record();
      }
    } catch (error) {
      this.error.set(errorMessage(error, 'Could not load sign-in location settings.'));
    }
  }

  async save(enabled: boolean) {
    if (this.busy()) return;
    const canRecord = this.preference()?.canRecord;
    await this.run(async () => {
      await this.api.put('/users/me/sign-in-location', { enabled, consent: enabled });
      await this.load();
      if (enabled && canRecord) await this.record(true);
      else this.feedback.set(enabled ? 'Location sharing can apply at your next sign-in.' : 'Future sign-ins will not collect your location.');
    });
  }

  async shareManually() { await this.run(() => this.record(true)); }

  private async record(showFeedback = false) {
    const position = await new Promise<SignInLocation | null>(resolve => navigator.geolocation.getCurrentPosition(
      ({ coords: { latitude, longitude, accuracy } }) => resolve({ latitude, longitude, accuracy }),
      () => resolve(null),
      { timeout: 5000, maximumAge: 0 },
    ));
    if (!position) {
      if (showFeedback) this.feedback.set('Your browser did not share a location.');
      return;
    }
    await this.api.post('/users/me/sign-in-location', position);
    this.preference.update(value => value && { ...value, canRecord: false });
    if (showFeedback) this.feedback.set('Location shared for this sign-in.');
  }

  private async run(action: () => Promise<void>) {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    this.feedback.set('');
    try { await action(); }
    catch (error) { this.error.set(errorMessage(error, 'Could not update sign-in location.')); }
    finally { this.busy.set(false); }
  }
}
