import { Component, DestroyRef, computed, inject, signal } from '@angular/core';
import { FormsModule, NgForm } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { Api, errorMessage, SessionStore } from './core';
import { PublicHeader } from './public';
import { ReviewNotifications } from './review-notifications';

interface ReviewState {
  status: string;
  emailVerified: boolean;
  requiresVerifiedEmail: boolean;
  emailDeliveryAvailable: boolean;
  decision?: { kind: string; reason: string | null };
}

@Component({
  selector: 'fcm-account-status',
  imports: [FormsModule, PublicHeader, ReviewNotifications, RouterLink],
  template: `
    <fcm-public-header />
    <main id="main-content" class="auth-page wrap">
      <section class="auth-card card stack">
        <h1>{{heading()}}</h1>
        @if (state(); as review) {
          @if (review.status === 'approved') {
            <p class="notice positive" role="status">Your account is ready.</p>
            <a class="button button-primary full" routerLink="/app">Open FCM</a>
          } @else if (review.status === 'rejected') {
            <p>Contact support if you want to appeal this decision.</p>
            @if (review.decision?.kind === 'account.rejected' && review.decision?.reason) {
              <p class="notice">{{review.decision?.reason}}</p>
            }
          } @else if (review.requiresVerifiedEmail === false) {
            <p>An Admin will review the email address and phone number you submitted. You can use FCM while you wait.</p>
            <a class="button button-primary full" routerLink="/app">Open FCM</a>
          } @else if (review.emailVerified) {
            <p>Your email is verified. An Admin needs to approve your account before you can use chats and games.</p>
          } @else {
            <p>Open the verification link in your email. If you used an old address, you can request a link for a different one.</p>
            @if (review.emailDeliveryAvailable) {
              <form class="form-stack" #emailForm="ngForm" (ngSubmit)="requestEmail(emailForm)">
                <label>Email address<input type="email" name="email" autocomplete="email" [(ngModel)]="email" email required maxlength="254"></label>
                <button class="button" type="submit" [disabled]="emailForm.invalid || sending()">Request verification link</button>
              </form>
            } @else {
              <p class="notice">Email delivery is unavailable. You can contact support while you wait.</p>
            }
          }
        }
        @if (feedback()) { <p class="notice positive" role="status">{{feedback()}}</p> }
        @if (problem()) { <p class="notice error" role="alert">{{problem()}}</p> }
        @if (state()?.status !== 'approved') {
          <a class="button button-primary full" routerLink="/account/support">Contact support</a>
        }
        <a class="button full" routerLink="/account/password">Change password</a>
        @if (state() && state()?.status !== 'approved') { <fcm-review-notifications /> }
        <div class="row">
          <button type="button" class="button" [disabled]="refreshing()" (click)="refresh()">Check status</button>
          <button type="button" class="button" (click)="signOut()">Sign out</button>
        </div>
      </section>
    </main>
  `,
})
export class AccountStatus {
  private readonly api = inject(Api);
  private readonly session = inject(SessionStore);
  readonly state = signal<ReviewState | null>(null);
  readonly refreshing = signal(false);
  readonly sending = signal(false);
  readonly problem = signal('');
  readonly feedback = signal('');
  email = '';
  readonly heading = computed(() => {
    const review = this.state();
    if (!review) return 'Account status';
    if (review.status === 'approved') return 'Account approved';
    if (review.status === 'rejected') return 'Account application rejected';
    return review.requiresVerifiedEmail === false || review.emailVerified ? 'Admin approval pending' : 'Verify your email';
  });

  constructor() {
    void this.refresh();
    const interval = setInterval(() => {
      if (document.visibilityState === 'visible' && this.state()?.status !== 'approved') void this.refresh();
    }, 10000);
    inject(DestroyRef).onDestroy(() => clearInterval(interval));
  }

  async refresh() {
    if (this.refreshing()) return;
    this.refreshing.set(true);
    try {
      const state = await this.api.get<ReviewState>('/auth/account-status');
      if (state.status === 'approved') await this.session.refresh();
      this.state.set(state);
      this.problem.set('');
    } catch (error) {
      this.problem.set(errorMessage(error, 'Could not check your account status.'));
    } finally {
      this.refreshing.set(false);
    }
  }

  async requestEmail(form: NgForm) {
    if (form.invalid || this.sending()) return;
    this.sending.set(true);
    this.feedback.set('');
    this.problem.set('');
    try {
      const result = await this.api.post<{ delivery?: string } | null>('/auth/verification-email', { email: this.email.trim() });
      this.feedback.set(result?.delivery === 'pickup' ? 'A verification link was saved in the development mail folder.' :
        'Your verification email has been queued.');
    } catch (error) {
      this.problem.set(errorMessage(error, 'Could not request a verification link.'));
    } finally {
      this.sending.set(false);
    }
  }

  async signOut() {
    try { await this.session.logout(); }
    catch (error) { this.problem.set(errorMessage(error, 'Could not sign out.')); }
  }
}
