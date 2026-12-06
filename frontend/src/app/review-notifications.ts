import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { errorMessage } from './core';
import { Pwa, PushSettings } from './pwa';

@Component({
  selector: 'fcm-review-notifications',
  imports: [FormsModule],
  template: `
    <details class="stack-tight">
      <summary>Browser alerts</summary>
      @if (settings(); as push) {
        @if (push.publicKey && pwa.supported) {
          <form class="form-stack" (ngSubmit)="save()">
            <label class="check-label"><input type="checkbox" name="account" [(ngModel)]="account"><span>Account decisions</span></label>
            <label class="check-label"><input type="checkbox" name="support" [(ngModel)]="support"><span>Support updates</span></label>
            <div class="row"><button class="button" type="submit" [disabled]="busy()">Save alert preferences</button>
              <button class="button" type="button" (click)="toggleBrowser(push.publicKey)" [disabled]="busy()">
                {{subscribed() ? 'Turn off on this browser' : 'Enable on this browser'}}
              </button></div>
          </form>
        } @else { <p class="muted">Browser alerts are unavailable here. You can check for updates on this page.</p> }
      } @else if (busy()) { <p class="muted" role="status">Checking browser alerts…</p> }
      @if (error()) { <p class="notice error" role="alert">{{error()}}</p> }
      @if (saved()) { <p class="muted" role="status">Alert preferences saved.</p> }
    </details>
  `,
})
export class ReviewNotifications {
  readonly pwa = inject(Pwa);
  readonly settings = signal<PushSettings | null>(null);
  readonly subscribed = signal(false);
  readonly busy = signal(false);
  readonly saved = signal(false);
  readonly error = signal('');
  account = false;
  support = true;

  constructor() {
    void this.run(async () => {
      const settings = await this.pwa.settings();
      this.account = settings.categories.account ?? false;
      this.support = settings.categories.support ?? true;
      this.settings.set(settings);
      this.subscribed.set(await this.pwa.isSubscribed());
    });
  }

  save() {
    return this.run(async () => {
      await this.pwa.saveCategories({ account: this.account, support: this.support });
      this.saved.set(true);
    });
  }

  toggleBrowser(key: string) {
    return this.run(async () => {
      if (this.subscribed()) await this.pwa.unsubscribe();
      else await this.pwa.subscribe(key);
      this.subscribed.set(await this.pwa.isSubscribed());
    });
  }

  private async run(operation: () => Promise<void>) {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    this.saved.set(false);
    try { await operation(); }
    catch (error) { this.error.set(errorMessage(error, 'The browser alerts could not be updated.')); }
    finally { this.busy.set(false); }
  }
}
