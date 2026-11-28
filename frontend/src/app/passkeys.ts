import { DatePipe } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Api, errorMessage } from './core';
import { createPasskey, passkeyError, passkeysSupported } from './webauthn';

interface Passkey {
  id: string;
  label: string;
  createdAt: string;
  lastUsedAt: string | null;
}
interface PasskeyList {
  enabled: boolean;
  items: Passkey[];
}

@Component({
  selector: 'fcm-passkeys',
  imports: [DatePipe, FormsModule],
  templateUrl: './passkeys.html',
})
export class Passkeys {
  private readonly api = inject(Api);
  private readonly request = new AbortController();
  readonly supported = passkeysSupported();
  readonly account = signal<PasskeyList | null>(null);
  readonly loading = signal(true);
  readonly busy = signal(false);
  readonly problem = signal('');
  readonly feedback = signal('');
  readonly adding = signal(false);
  readonly retiring = signal<Passkey | null>(null);
  readonly needsFactor = signal(false);
  label = '';
  password = '';
  code = '';

  constructor() {
    inject(DestroyRef).onDestroy(() => this.request.abort());
    void this.load();
  }

  async load() {
    this.loading.set(true);
    this.problem.set('');
    try {
      this.account.set(await this.api.get<PasskeyList>('/auth/passkeys'));
    } catch (error) {
      this.problem.set(errorMessage(error, 'Passkeys could not be loaded.'));
    } finally {
      this.loading.set(false);
    }
  }

  open(passkey?: Passkey) {
    this.resetForm();
    this.adding.set(!passkey);
    this.retiring.set(passkey ?? null);
    this.problem.set('');
    this.feedback.set('');
  }

  close() {
    this.resetForm();
    this.adding.set(false);
    this.retiring.set(null);
    this.problem.set('');
  }

  async submit() {
    const retiring = this.retiring();
    const label = this.label.trim();
    if (this.busy() || !this.password || (!retiring && (!this.supported || !this.account()?.enabled || !label))) return;
    this.busy.set(true);
    this.problem.set('');
    this.feedback.set('');
    const stepUp = { password: this.password, code: this.code.trim() || undefined };
    const signal = this.request.signal;
    let keepPassword = false;
    try {
      if (retiring) {
        await this.api.post('/auth/passkeys/' + retiring.id + '/retire', stepUp);
        this.account.update(current => current && { ...current, items: current.items.filter(key => key.id !== retiring.id) });
        this.feedback.set('Passkey removed from FCM.');
      } else {
        const { challengeId, publicKey } = await this.api.post<{
          challengeId: string; publicKey: PublicKeyCredentialCreationOptionsJSON;
        }>('/auth/passkeys/register/options', { label, ...stepUp });
        const credential = await createPasskey(publicKey, signal);
        if (signal.aborted) return;
        const created = await this.api.post<Passkey>('/auth/passkeys/register/complete', { challengeId, credential });
        this.account.update(current => current && { ...current, items: [created, ...current.items] });
        this.feedback.set('Passkey added. You can use it on the sign-in page.');
      }
      this.close();
    } catch (error) {
      if (signal.aborted) return;
      if (error instanceof HttpErrorResponse && error.status === 428) {
        this.needsFactor.set(true);
        this.problem.set('Enter your authenticator code to continue.');
        keepPassword = true;
      } else {
        this.problem.set(passkeyError(error));
      }
    } finally {
      if (!keepPassword) this.password = '';
      this.code = '';
      this.busy.set(false);
    }
  }

  private resetForm() {
    this.label = this.password = this.code = '';
    this.needsFactor.set(false);
  }
}
