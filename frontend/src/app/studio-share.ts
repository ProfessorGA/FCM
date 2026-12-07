import { Component, DestroyRef, ElementRef, inject, input, signal, viewChild } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import { Api, errorMessage } from './core';
import { AttachmentLease, AttachmentQuote, attachmentPriceChanged, ChatAttachments } from './chat-attachments';
import { preparePhoto } from './prepare-photo';
import type { Friends, Person } from './workspace';

interface Preview { data: Blob; url: string; quote: AttachmentQuote }

@Component({
  selector: 'fcm-studio-share',
  imports: [FormsModule],
  template: `
    <button type="button" class="button" (click)="open()" [disabled]="disabled()">Send to a friend</button>
    <dialog #dialog class="card studio-share" aria-label="Send design to a friend" (close)="reset()"
      (cancel)="sending() && $event.preventDefault()">
      <form class="form-stack" #form="ngForm" (ngSubmit)="send()">
        <h2>Send design to a friend</h2>
        @if (problem()) { <p class="notice error" role="alert">{{problem()}}</p> }
        @if (loading()) { <p class="muted" role="status">Preparing your design…</p> }
        @if (preview(); as design) {
          <img [src]="design.url" alt="Design to send">
          @if (friends().length) {
            <label>Friend
              <select name="friend" aria-label="Friend" [(ngModel)]="friendId" required [disabled]="sending() || started()">
                <option value="">Choose a friend</option>
                @for (friend of friends(); track friend.id) {
                  <option [value]="friend.id">{{friend.displayName}} {{'@' + friend.username}}</option>
                }
              </select>
            </label>
          } @else { <p class="muted">Add a friend before sending a design.</p> }
        }
        <div class="row">
          @if (preview(); as design) {
            <button type="submit" class="button button-primary" [disabled]="form.invalid || !friendId || sending()">
              {{sending() ? 'Sending…' : 'Send for ' + design.quote.coins + ' coins'}}
            </button>
          }
          <button type="button" class="button" (click)="dialog.close()" [disabled]="sending()">Close</button>
        </div>
      </form>
    </dialog>
  `,
  styles: `
    .studio-share { width: min(28rem, calc(100vw - 24px)); max-height: calc(100dvh - 24px); }
    .studio-share::backdrop { background: rgb(9 7 18 / 66%); }
    .studio-share img { display: block; width: 100%; max-height: 34dvh; object-fit: contain; border-radius: 10px; }
  `,
})
export class StudioShare {
  private readonly api = inject(Api);
  private readonly router = inject(Router);
  private readonly attachments = inject(ChatAttachments);
  private readonly dialog = viewChild.required<ElementRef<HTMLDialogElement>>('dialog');
  readonly source = input.required<HTMLCanvasElement>();
  readonly title = input('');
  readonly disabled = input(false);
  readonly preview = signal<Preview | null>(null);
  readonly friends = signal<Person[]>([]);
  readonly problem = signal('');
  readonly loading = signal(false);
  readonly sending = signal(false);
  readonly started = signal(false);
  friendId = '';
  private operationId = '';
  private caption = '';
  private lease?: AttachmentLease;
  private attempt = 0;

  constructor() { inject(DestroyRef).onDestroy(() => this.reset()); }

  async open() {
    this.reset();
    const attempt = this.attempt;
    this.caption = this.title().trim();
    this.loading.set(true);
    this.dialog().nativeElement.showModal();
    try {
      const features = await this.attachments.capabilities();
      if (this.attempt !== attempt) return;
      if (!features.enabled) { this.problem.set('Chat attachments are paused.'); return; }
      const snapshot = await new Promise<Blob | null>(resolve => this.source().toBlob(resolve, 'image/png'));
      if (!snapshot) throw new Error('This design could not be exported.');
      const [data, directory, quote] = await Promise.all([
        preparePhoto(new File([snapshot], 'design.png', { type: 'image/png' })),
        this.api.get<Friends>('/friends'), this.attachments.quote('photo'),
      ]);
      if (this.attempt !== attempt) return;
      this.friends.set(directory.friends);
      this.preview.set({ data, quote, url: URL.createObjectURL(data) });
    } catch (error) {
      if (this.attempt === attempt) this.problem.set(errorMessage(error, 'The design could not be prepared.'));
    } finally { if (this.attempt === attempt) this.loading.set(false); }
  }

  async send() {
    const preview = this.preview();
    if (!preview || !this.friends().some(friend => friend.id === this.friendId) || this.sending()) return;
    const attempt = this.attempt;
    this.started.set(true);
    this.sending.set(true);
    this.problem.set('');
    try {
      const room = await this.api.post<{ id: string }>('/conversations/direct', { userId: this.friendId });
      if (attempt !== this.attempt) return;
      const lease = await this.attachments.reserve(room.id, { kind: 'photo', bytes: preview.data.size,
        caption: this.caption, operationId: this.operationId, quoteVersion: preview.quote.version });
      if (attempt !== this.attempt) { this.attachments.cancel(lease); return; }
      this.lease = lease;
      await this.attachments.commit(lease, preview.data);
      if (attempt !== this.attempt) return;
      this.lease = undefined;
      this.dialog().nativeElement.close();
      await this.router.navigate(['/app/chats', room.id]);
    } catch (error) {
      if (attempt !== this.attempt) return;
      if (attachmentPriceChanged(error)) {
        if (this.lease) this.attachments.cancel(this.lease);
        this.lease = undefined;
        this.operationId = crypto.randomUUID();
        const quote = await this.attachments.quote('photo').catch(() => null);
        if (quote && attempt === this.attempt) this.preview.set({ ...preview, quote });
      }
      if (attempt === this.attempt) this.problem.set(errorMessage(error, 'The design could not be sent.'));
    } finally { if (attempt === this.attempt) this.sending.set(false); }
  }

  reset() {
    this.attempt++;
    if (this.lease) this.attachments.cancel(this.lease);
    this.lease = undefined;
    const preview = this.preview();
    if (preview) URL.revokeObjectURL(preview.url);
    this.preview.set(null);
    this.friends.set([]);
    this.friendId = '';
    this.problem.set('');
    this.loading.set(false);
    this.sending.set(false);
    this.started.set(false);
    this.operationId = crypto.randomUUID();
  }
}
