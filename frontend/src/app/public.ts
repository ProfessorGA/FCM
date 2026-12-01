import { Location } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, computed, DestroyRef, ElementRef, inject, signal, viewChild } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { ArrowUpRight, Bell, CircleCheck, Gamepad2, KeyRound, LockKeyhole, LucideAngularModule, MessageCircle, ShieldCheck, Sparkles, Users } from 'lucide-angular';
import { ADMIN_PASSWORD_CHANGED, Api, errorMessage, homeFor, Session, SessionStore, SignInLocation } from './core';
import { Analytics } from './analytics';
import { getPasskey, passkeyError, passkeysSupported } from './webauthn';

@Component({
  selector: 'fcm-public-header',
  imports: [RouterLink],
  template: `
    <header class="public-header wrap">
      <a class="brand" routerLink="/" aria-label="FCM home"><span class="brand-mark" aria-hidden="true"><i></i><i></i><i></i><i></i></span> FCM</a>
      <nav aria-label="Public navigation">
        <a class="public-nav-link" routerLink="/privacy">Privacy</a>
        <a class="public-nav-link" routerLink="/help">Help</a>
        <a class="button button-quiet" routerLink="/login">Sign in</a>
      </nav>
    </header>
  `,
})
export class PublicHeader {}

@Component({
  selector: 'fcm-landing',
  imports: [PublicHeader, RouterLink, LucideAngularModule],
  templateUrl: './public-landing.html',
})
export class Landing {
  readonly icons = { ArrowUpRight, Bell, Gamepad2, LockKeyhole, MessageCircle, ShieldCheck, Sparkles, Users };
}

type AuthKind = 'login' | 'register' | 'verify' | 'resend' | 'forgot' | 'reset' | 'admin';
type EmailDelivery = { delivery: 'pickup' } | null;
const titles: Record<AuthKind, string> = {
  login: 'Good to see you.',
  register: 'Make yourself at home.',
  verify: 'Verify your email.',
  resend: 'Resend verification.',
  forgot: 'Recover your account.',
  reset: 'Set a new password.',
  admin: 'Admin sign in.',
};
const descriptions: Record<AuthKind, string> = {
  login: 'Use the username and password for your account.',
  register: 'Join your friends for private chats and game nights.',
  verify: 'Confirm this email address before signing in.',
  resend: 'Enter the email address you used to register.',
  forgot: 'Enter the verified email address on your account.',
  reset: 'Choose a new password for your account.',
  admin: 'Use your assigned FCM administrator credentials.',
};

@Component({
  selector: 'fcm-auth-page',
  imports: [PublicHeader, FormsModule, RouterLink, LucideAngularModule],
  templateUrl: './public-auth.html',
  styles: `
    .registration-confirmation {
      width: min(calc(100% - 32px), 424px);
      padding: 24px;
      border: 1px solid var(--border);
      border-radius: var(--radius);
      background: var(--panel);
      color: var(--text);
    }
    .registration-confirmation::backdrop { background: rgb(8 6 14 / 65%); }
  `,
})
export class AuthPage {
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly registerConfirmation = viewChild<ElementRef<HTMLDialogElement>>('registerConfirmation');
  readonly registrationContinue = viewChild<ElementRef<HTMLAnchorElement>>('registrationContinue');
  readonly session = inject(SessionStore);
  readonly kind = this.route.snapshot.data['kind'] as AuthKind;
  readonly title = titles[this.kind];
  readonly description = descriptions[this.kind];
  readonly icons = { CircleCheck, KeyRound, LockKeyhole, Sparkles };
  readonly busy = signal(false);
  readonly success = signal('');
  readonly emailPickup = signal(false);
  readonly problem = signal('');
  readonly factor = signal(false);
  readonly unavailable = this.route.snapshot.queryParamMap.has('unavailable');
  readonly token = this.route.snapshot.queryParamMap.get('token');
  readonly isLogin = this.kind === 'login' || this.kind === 'admin';
  readonly passwordChanged = this.kind === 'admin' && this.router.currentNavigation()?.extras.info === ADMIN_PASSWORD_CHANGED;
  readonly hasPassword = this.isLogin || this.kind === 'register' || this.kind === 'reset';
  readonly minPasswordLength = this.isLogin ? 1 : 12;
  readonly canUsePasskey = this.kind === 'login' && passkeysSupported();
  readonly deviceTransfer = this.kind === 'login'
    ? /^connect-device=([A-Za-z0-9_-]{43})$/.exec(this.route.snapshot.fragment ?? '')?.[1] : undefined;
  readonly registrationTitle = 'Admin approval pending';
  readonly registrationNextSteps = 'You can sign in and use FCM now. An Admin will review the phone number and email address you submitted.';
  private readonly passkeyRequest = new AbortController();
  username = '';
  password = '';
  fullName = '';
  email = '';
  phone = '';
  consentAccepted = false;
  shareLocation = false;
  duration = '60';
  customMinutes = 90;
  factorCode = '';

  constructor() {
    inject(DestroyRef).onDestroy(() => this.passkeyRequest.abort());
    if (this.deviceTransfer) inject(Location).replaceState('/login', '', history.state);
  }

  durationMinutes() {
    return this.duration === 'custom' ? this.customMinutes : Number(this.duration);
  }

  validDuration() {
    const duration = this.durationMinutes();
    return Number.isInteger(duration) && duration >= 5 && duration <= 480;
  }

  async signInWithPasskey() {
    const durationMinutes = this.durationMinutes();
    if (!this.canUsePasskey || this.busy() || !this.validDuration()) return;
    this.problem.set('');
    this.busy.set(true);
    const signal = this.passkeyRequest.signal;
    try {
      const { challengeId, publicKey } = await this.api.post<{
        challengeId: string; publicKey: PublicKeyCredentialRequestOptionsJSON;
      }>('/auth/passkeys/sign-in/options', { durationMinutes });
      const credential = await getPasskey(publicKey, signal);
      if (signal.aborted) return;
      const location = await this.readSignInLocation();
      if (signal.aborted) return;
      const active = await this.session.loginWithPasskey(challengeId, credential, location);
      if (!signal.aborted) await this.enter(active);
    } catch (error) {
      if (!signal.aborted) this.problem.set(passkeyError(error));
    } finally {
      this.factorCode = this.password = '';
      this.busy.set(false);
    }
  }

  async submit() {
    if (this.busy() || this.success()) return;
    this.problem.set('');
    this.busy.set(true);
    let keepPassword = false;
    try {
      switch (this.kind) {
        case 'login':
        case 'admin': {
          const duration = this.durationMinutes();
          const location = await this.readSignInLocation();
          if (this.passkeyRequest.signal.aborted) return;
          const active = await this.session.login(this.username.trim(), this.password, duration, this.kind === 'admin',
            this.factorCode.trim() || undefined, location);
          await this.enter(active);
          break;
        }
        case 'register': {
          await this.api.post('/auth/register', {
            fullName: this.fullName.trim(), username: this.username.trim(),
            email: this.email.trim(), phone: this.phone.trim(),
            password: this.password, consentAccepted: this.consentAccepted,
          });
          this.success.set(this.registrationTitle);
          this.registerConfirmation()?.nativeElement.showModal?.();
          break;
        }
        case 'verify':
          await this.api.post('/auth/verify', { token: this.token });
          this.success.set('Your email is verified. You can sign in now.');
          break;
        case 'resend': {
          const delivery = await this.api.post<EmailDelivery>('/auth/resend-verification', { email: this.email.trim() });
          this.emailAccepted(delivery, 'verification');
          break;
        }
        case 'forgot': {
          const delivery = await this.api.post<EmailDelivery>('/auth/forgot', { email: this.email.trim() });
          this.emailAccepted(delivery, 'reset');
          break;
        }
        case 'reset':
          await this.api.post('/auth/reset', { token: this.token, password: this.password });
          this.success.set('Your new password is ready. Sign in to continue.');
          break;
      }
    } catch (error) {
      if (this.kind === 'login' && error instanceof HttpErrorResponse && error.status === 428) {
        this.factor.set(true);
        this.problem.set('Enter your authenticator code or an unused recovery code.');
        keepPassword = true;
      } else {
        this.problem.set(errorMessage(error));
      }
    } finally {
      if (!keepPassword) this.password = '';
      this.factorCode = '';
      this.busy.set(false);
    }
  }

  private async readSignInLocation(): Promise<SignInLocation | undefined> {
    if (this.kind !== 'login' || !this.shareLocation || !navigator.geolocation) return undefined;
    return new Promise(resolve => navigator.geolocation.getCurrentPosition(
      ({ coords: { latitude, longitude, accuracy } }) => resolve({ latitude, longitude, accuracy }),
      () => resolve(undefined),
      { enableHighAccuracy: true, timeout: 5000, maximumAge: 0 },
    ));
  }

  private emailAccepted(delivery: EmailDelivery, action: 'verification' | 'reset') {
    this.emailPickup.set(delivery?.delivery === 'pickup');
    const destination = this.emailPickup() ? 'saved locally' : 'sent by email';
    this.success.set(`If the email address is eligible, a ${action} link will be ${destination}.`);
  }

  private async enter(active: Session) {
    const home = homeFor(active.mode);
    if (this.deviceTransfer && active.mode === 'main') {
      this.session.holdDeviceTransfer(this.deviceTransfer);
      await this.router.navigateByUrl('/app/devices', { replaceUrl: true });
      return;
    }
    const ticket = sessionStorage.getItem('fcm:room-resume');
    if (ticket && (active.mode === 'main' || active.mode === 'demo')) {
      try {
        const room = await this.api.post<{ id: string }>('/rooms/resume', { ticket });
        sessionStorage.removeItem('fcm:room-resume');
        await this.router.navigateByUrl(home + '/games/' + room.id, { replaceUrl: true });
        return;
      } catch (error) {
        if (error instanceof HttpErrorResponse && error.status >= 400 && error.status < 500) {
          sessionStorage.removeItem('fcm:room-resume');
        }
      }
    }
    const next = this.route.snapshot.queryParamMap.get('returnTo');
    const join = next?.startsWith('/join/') && (active.mode === 'main' || active.mode === 'demo');
    const allowed = !next?.includes('\\') && (next === home || next?.startsWith(home + '/') || join);
    await this.router.navigateByUrl(allowed && next ? next : home, { replaceUrl: true });
  }
}

@Component({
  selector: 'fcm-public-info',
  imports: [PublicHeader, FormsModule, RouterLink],
  template: `
    <fcm-public-header />
    <main id="main-content" class="public-info wrap">
      @switch (kind()) {
        @case ('privacy') {
          <p class="kicker">Your account</p><h1>Privacy &amp; consent</h1>
          <section><h2>Account review</h2><p>Authorized administrators can view the email address and phone number you submit for manual account review.</p></section>
          <section><h2>Chats and rooms</h2><p>FCM processes chat messages on the server to deliver, store and search messages. Authorized Super Admins can review private chat content for safety and support. Access is audited. People in the conversation may keep their own copies.</p></section>
          <section><h2>Activity and analytics</h2><p>Essential logs keep sign-in and the service working. Optional analytics are limited to activity within FCM and require your consent. Guest detail is retained for 7 days and registered detail for 30 days. Aggregates may be kept longer.</p></section>
          <section><h2>Optional sign-in location</h2><p>If you choose to share your location at sign-in and allow it in your browser, FCM stores the coordinates and reported accuracy with that session. Super Admins can see them in audited investigations for 30 days.</p></section>
          @if (!session.current()) {
            <section class="stack">
              <h2>Optional guest analytics</h2>
              <p>Allow FCM to record the public sections you visit, time spent, and broad browser and operating system types.</p>
              @if (analytics.guestAvailable()) {
                <div class="row"><span class="pill">{{analytics.guestAccepted() ? 'Enabled' : 'Off'}}</span><button type="button" class="button" [disabled]="busy()" (click)="saveGuestConsent()">{{analytics.guestAccepted() ? 'Turn off' : 'Allow analytics'}}</button></div>
              } @else {
                <p class="muted">Guest analytics are paused across FCM.</p>
              }
              @if (problem()) { <p class="notice error" role="alert">{{problem()}}</p> }
            </section>
          }
          <section><h2>Session and notification controls</h2><p>See active sessions, review trusted devices and manage consent from the Privacy center after signing in. Notification previews are generic unless you choose otherwise.</p></section>
          <a class="button" routerLink="/app/privacy">Open privacy center</a>
        }
        @case ('help') {
          <p class="kicker">Support</p><h1>Help with FCM</h1>
          <section><h2>Access your account</h2><p>Enter your phone number and email when you register for Admin review. Sign in with your username and password and use FCM while approval is pending.</p><a routerLink="/forgot-password">Reset your password with a verified email</a></section>
          <section><h2>Join a game</h2><p>Open Games after signing in and enter the room code your friend shared. The same link works with either eligible credential.</p></section>
          <section><h2>When the server wakes up</h2><p>Sign-in and chat can take longer after the service has been idle. Keep the page open while it connects and retry any failed messages using their existing draft in the conversation.</p></section>
          <a class="button" routerLink="/app/help">Open support</a>
        }
        @default {
          <h1>Page not found</h1><p>Check the address or return to the FCM homepage.</p>
          <a class="button" routerLink="/">Go home</a>
        }
      }
    </main>
  `,
})
export class PublicInfo {
  private readonly route = inject(ActivatedRoute);
  readonly kind = computed(() => this.route.snapshot.data['kind']);
  readonly session = inject(SessionStore);
  readonly analytics = inject(Analytics);
  readonly busy = signal(false);
  readonly problem = signal('');

  constructor() {
    if (this.kind() === 'privacy') void this.analytics.loadGuestConsent().catch(() => undefined);
  }

  async saveGuestConsent() {
    this.busy.set(true);
    this.problem.set('');
    try { await this.analytics.saveGuestConsent(!this.analytics.guestAccepted()); }
    catch (error) { this.problem.set(errorMessage(error)); }
    finally { this.busy.set(false); }
  }
}
