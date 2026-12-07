import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { Api, errorMessage } from './core';
import { PublicHeader } from './public';
import { RecoveryMessages, RecoveryThread } from './recovery-messages';

const route = '/auth/password-recovery';

@Component({
  selector: 'fcm-password-help',
  imports: [FormsModule, PublicHeader, RecoveryMessages, RouterLink],
  templateUrl: './password-help.html',
})
export class PasswordHelp {
  private readonly api = inject(Api);
  private revision = 0;
  readonly thread = signal<RecoveryThread | null>(null);
  readonly loading = signal(true);
  readonly busy = signal(false);
  readonly problem = signal('');
  username = '';
  draft = '';

  constructor() {
    void this.refresh();
    const timer = setInterval(() => {
      if (this.thread() && !this.busy() && document.visibilityState === 'visible') void this.refresh(true);
    }, 12000);
    inject(DestroyRef).onDestroy(() => { clearInterval(timer); this.revision++; });
  }

  async refresh(quiet = false) {
    const version = ++this.revision;
    if (!quiet) {
      this.loading.set(true);
      this.problem.set('');
    }
    try {
      const result = await this.api.get<RecoveryThread>(route);
      if (this.revision === version) this.thread.set(result);
    } catch (error) {
      if (this.revision !== version) return;
      if (error instanceof HttpErrorResponse && error.status === 404) this.thread.set(null);
      else if (!quiet) this.problem.set(errorMessage(error, 'Could not open the recovery request.'));
    } finally {
      if (this.revision === version) this.loading.set(false);
    }
  }

  async submit(reply: boolean) {
    if (this.busy() || (reply ? !this.draft.trim() : !this.username.trim())) return;
    const version = ++this.revision;
    this.busy.set(true);
    this.problem.set('');
    try {
      const message = this.draft.trim();
      const result = reply
        ? await this.api.post<RecoveryThread>(route + '/messages', { message })
        : await this.api.post<RecoveryThread>(route, { username: this.username.trim(), message });
      if (this.revision !== version) return;
      this.thread.set(result);
      this.draft = '';
    } catch (error) {
      if (this.revision === version) this.problem.set(errorMessage(error, 'Could not send the request.'));
    } finally {
      if (this.revision === version) this.busy.set(false);
    }
  }

  startAgain() {
    ++this.revision;
    this.loading.set(false);
    this.thread.set(null);
    this.problem.set('');
    this.username = this.draft = '';
  }
}
