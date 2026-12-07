import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, errorMessage, SessionStore } from './core';
import { PublicHeader } from './public';

@Component({
  selector: 'fcm-password-form',
  imports: [FormsModule, PublicHeader, RouterLink],
  templateUrl: './password-form.html',
})
export class PasswordForm {
  private readonly api = inject(Api);
  readonly session = inject(SessionStore);
  readonly temporary = inject(ActivatedRoute).snapshot.data['temporary'] === true;
  readonly busy = signal(false);
  readonly saved = signal(false);
  readonly problem = signal('');
  username = '';
  current = '';
  password = '';
  confirm = '';

  async submit() {
    if (this.busy() || this.password.length < 12 || !this.current) return;
    this.problem.set('');
    if (this.password !== this.confirm) {
      this.problem.set('Enter the same new password in both fields.');
      return;
    }
    this.busy.set(true);
    try {
      if (this.temporary) {
        await this.api.post('/auth/password-recovery/replace', {
          username: this.username.trim(), temporaryPassword: this.current.trim(), newPassword: this.password,
        });
      } else {
        await this.session.changeMemberPassword(this.current, this.password);
      }
      this.current = this.password = this.confirm = '';
      this.saved.set(true);
    } catch (error) {
      this.problem.set(errorMessage(error, 'Could not change your password.'));
    } finally { this.busy.set(false); }
  }
}
