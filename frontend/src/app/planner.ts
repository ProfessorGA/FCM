import { DatePipe } from '@angular/common';
import { Component, DestroyRef, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router } from '@angular/router';
import { Api, errorMessage, query } from './core';

interface Person { id: string; username: string; displayName: string }
interface Plan {
  id: string; title: string; details: string; owner: Person; category: string; startsAt: string; cancelledAt: string | null;
  own: boolean; rsvp: string | null;
}
interface Plans { items: Plan[]; nextCursor: string | null }
interface PlanDetail { event: Plan; attendees: { person: Person; status: string; respondedAt: string | null }[] }

@Component({
  selector: 'fcm-planner',
  imports: [DatePipe, FormsModule],
  templateUrl: './planner.html',
  styleUrl: './community.css',
})
export class Planner {
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  readonly categories = [
    { id: 'lunch', label: 'Lunch' }, { id: 'trip', label: 'Trip' }, { id: 'movie', label: 'Movie' },
    { id: 'birthday', label: 'Birthday' }, { id: 'gaming', label: 'Game night' }, { id: 'other', label: 'Other' },
  ];
  readonly replies = [{ id: 'going', label: 'Going' }, { id: 'maybe', label: 'Maybe' }, { id: 'declined', label: 'Decline' }];
  readonly items = signal<Plan[]>([]);
  readonly cursor = signal<string | null>(null);
  readonly older = signal(false);
  readonly busy = signal(false);
  readonly error = signal('');
  readonly feedback = signal('');
  readonly composing = signal(false);
  readonly invitees = signal<Person[]>([]);
  readonly invited = signal<string[]>([]);
  readonly selected = signal<PlanDetail | null>(null);
  readonly confirmCancel = signal(false);
  readonly draft = { title: '', details: '', category: 'lunch', localTime: '' };
  readonly now = signal(Date.now());
  private pending?: { input: string; id: string };

  constructor() {
    const clock = setInterval(() => this.now.set(Date.now()), 30_000);
    inject(DestroyRef).onDestroy(() => clearInterval(clock));
    void this.run(async () => {
      await this.load();
      const event = this.route.snapshot.queryParamMap.get('event');
      if (event && /^[da-f]{8}(?:-[da-f]{4}){3}-[da-f]{12}$/i.test(event)) await this.detail(event);
    });
  }

  category(id: string) { return this.categories.find(row => row.id === id)?.label ?? id; }
  replyLabel(id: string) { return this.replies.find(row => row.id === id)?.label ?? 'Invited'; }

  countdown(plan: Plan) {
    if (plan.cancelledAt) return 'Cancelled';
    const minutes = Math.ceil((Date.parse(plan.startsAt) - this.now()) / 60_000);
    if (minutes <= 0) return 'Started';
    if (minutes < 60) return 'In ' + minutes + ' min';
    if (minutes < 1_440) return 'In ' + Math.ceil(minutes / 60) + ' hr';
    const days = Math.ceil(minutes / 1_440);
    return 'In ' + days + (days === 1 ? ' day' : ' days');
  }

  canRespond(plan: Plan) { return !plan.cancelledAt && Date.parse(plan.startsAt) > this.now(); }

  switchWindow(past: boolean) {
    return this.run(async () => {
      this.older.set(past);
      await this.load();
    });
  }

  refresh(more = false) {
    return this.run(async () => {
      await this.load(more ? this.cursor() : null);
      if (!more && this.selected()) await this.detail(this.selected()!.event.id);
    });
  }

  newPlan() {
    return this.run(async () => {
      this.composing.set(true);
      this.invitees.set(await this.api.get<Person[]>('/planner/invitees'));
    });
  }

  toggleGuest(id: string, include: boolean) {
    this.invited.update(list => include ? list.length < 20 ? [...list, id] : list : list.filter(item => item !== id));
  }

  create() {
    const startsAt = new Date(this.draft.localTime);
    if (!Number.isFinite(startsAt.getTime())) { this.error.set('Choose a valid local start date and time.'); return; }
    return this.run(async () => {
      const body = { title: this.draft.title.trim(), details: this.draft.details.trim(),
        category: this.draft.category, startsAt: startsAt.toISOString(), guests: this.invited().slice().sort() };
      const input = JSON.stringify(body);
      this.pending = this.pending?.input === input ? this.pending : { input, id: crypto.randomUUID() };
      const result = await this.api.post<{ id: string }>('/planner/events', { ...body, operationId: this.pending.id });
      this.pending = undefined;
      this.draft.title = this.draft.details = this.draft.localTime = '';
      this.composing.set(false);
      this.invited.set([]);
      this.older.set(false);
      await this.load();
      await this.detail(result.id);
      this.feedback.set('Plan created.');
    });
  }

  open(id: string) {
    return this.run(async () => {
      await this.detail(id);
      await this.router.navigate([], { relativeTo: this.route, queryParams: { event: id }, replaceUrl: true });
    });
  }

  close() {
    this.selected.set(null);
    this.confirmCancel.set(false);
    void this.router.navigate([], { relativeTo: this.route, queryParams: { event: null }, replaceUrl: true });
  }

  respond(plan: Plan, status: string) {
    return this.run(async () => {
      await this.api.put('/planner/events/' + plan.id + '/rsvp', { status });
      await this.detail(plan.id);
      await this.load();
      this.feedback.set('Response saved.');
    });
  }

  cancel(plan: Plan) {
    if (!this.confirmCancel()) return;
    return this.run(async () => {
      await this.api.post('/planner/events/' + plan.id + '/cancel');
      await this.detail(plan.id);
      await this.load();
      this.feedback.set('Plan cancelled.');
    });
  }

  private async load(before: string | null = null) {
    const page = await this.api.get<Plans>('/planner/events' + query({ past: this.older() ? 'true' : null, before }));
    this.items.update(items => before ? [...items, ...page.items.filter(row => !items.some(item => item.id === row.id))] : page.items);
    this.cursor.set(page.nextCursor);
  }

  private async detail(id: string) {
    this.selected.set(await this.api.get<PlanDetail>('/planner/events/' + id));
    this.confirmCancel.set(false);
  }

  private async run(work: () => Promise<void>) {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    this.feedback.set('');
    try { await work(); }
    catch (error) { this.error.set(errorMessage(error, 'Planner is unavailable. Please try again.')); }
    finally { this.busy.set(false); }
  }
}
