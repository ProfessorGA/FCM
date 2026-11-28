import { DatePipe } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import { Api, errorMessage, query, SessionStore } from './core';
import { erasureLabels, ErasureRequest } from './data-rights';

interface ReviewRequest extends ErasureRequest {
  userId: string;
  username: string;
}

interface ReviewPage {
  items: ReviewRequest[];
  nextCursor: string | null;
}

type Decision = 'hold' | 'release' | 'fulfill' | 'decline';
const actions: Record<Decision, string> = {
  hold: 'Place on hold',
  release: 'Release hold',
  fulfill: 'Fulfill erasure',
  decline: 'Decline request',
};

@Component({
  selector: 'fcm-erasure-review',
  imports: [DatePipe, FormsModule],
  templateUrl: './erasure-review.html',
})
export class ErasureReview {
  private readonly api = inject(Api);
  private readonly session = inject(SessionStore);
  private readonly router = inject(Router);
  readonly items = signal<ReviewRequest[]>([]);
  readonly cursor = signal<string | null>(null);
  readonly loading = signal(false);
  readonly busy = signal(false);
  readonly selected = signal<ReviewRequest | null>(null);
  readonly problem = signal('');
  readonly feedback = signal('');
  readonly labels = erasureLabels;
  readonly actions = actions;
  action: Decision | '' = '';
  reason = '';

  constructor() { void this.load(); }

  allowed(item: ReviewRequest): Decision[] {
    if (item.status === 'pending') return ['hold', 'fulfill', 'decline'];
    if (item.status === 'held') return ['release'];
    return [];
  }

  async load(more = false) {
    if (this.loading() || (more && !this.cursor())) return;
    this.loading.set(true);
    this.problem.set('');
    try {
      const result = await this.api.get<ReviewPage>('/super-admin/privacy/erasure-requests' + query({ before: more ? this.cursor() : null }));
      this.items.update(items => more ? [...items, ...result.items] : result.items);
      this.cursor.set(result.nextCursor);
    } catch (error) {
      this.problem.set(errorMessage(error, 'Erasure requests could not be loaded.'));
    } finally { this.loading.set(false); }
  }

  open(item: ReviewRequest) {
    this.selected.set(item);
    this.reason = '';
    const allowed = this.allowed(item);
    this.action = allowed.length === 1 ? allowed[0] : '';
    this.problem.set('');
    this.feedback.set('');
  }

  close() {
    this.selected.set(null);
    this.action = this.reason = '';
  }

  async decide() {
    const item = this.selected();
    const action = this.action;
    const reason = this.reason.trim();
    if (!item || !action || !this.allowed(item).includes(action) || reason.length < 12 || reason.length > 500 || this.busy()) return;
    this.busy.set(true);
    this.problem.set('');
    try {
      await this.api.post('/super-admin/privacy/erasure-requests/' + item.id + '/decision', { action, reason });
      this.close();
      this.feedback.set('Erasure decision recorded.');
      await this.load();
    } catch (error) {
      this.problem.set(errorMessage(error, 'The erasure decision could not be recorded.'));
    } finally { this.busy.set(false); }
  }

  async exit() {
    if (this.busy()) return;
    this.busy.set(true);
    this.problem.set('');
    try {
      await this.session.exitElevation();
      await this.router.navigateByUrl('/admin', { replaceUrl: true });
    } catch (error) {
      this.problem.set(errorMessage(error));
    } finally { this.busy.set(false); }
  }
}
