import { DatePipe } from '@angular/common';
import { Component, input } from '@angular/core';

export interface RecoveryThread {
  id: string;
  username: string;
  closed: boolean;
  expiresAt: string;
  messages: { id: string; fromAdmin: boolean; createdAt: string; body: string }[];
}

@Component({
  selector: 'fcm-recovery-messages',
  imports: [DatePipe],
  template: `
    <div class="messages" role="log" aria-label="Recovery conversation">
      @for (message of thread().messages; track message.id) {
        <article class="message" [class.from-staff]="message.fromAdmin">
          <div class="row row-spaced">
            <strong>{{message.fromAdmin ? 'Admin' : staff() ? 'Requester' : 'You'}}</strong>
            <time class="muted" [attr.datetime]="message.createdAt">{{message.createdAt | date:'short'}}</time>
          </div>
          <p>{{message.body}}</p>
        </article>
      } @empty {
        <p class="muted">There are no messages yet.</p>
      }
    </div>
  `,
  styles: `
    .messages { display: grid; gap: 10px; max-height: min(44dvh, 32rem); overflow-y: auto; overscroll-behavior: contain; }
    .message { border: 1px solid var(--line); background: var(--surface); border-radius: 12px; padding: 12px; }
    .message.from-staff { border-inline-start: 3px solid var(--primary); }
    .message p { margin: 8px 0 0; white-space: pre-wrap; overflow-wrap: anywhere; }
  `,
})
export class RecoveryMessages {
  readonly thread = input.required<RecoveryThread>();
  readonly staff = input(false);
}
