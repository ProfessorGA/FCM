import { DatePipe } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute } from '@angular/router';
import { Api, errorMessage } from './core';

type Status = 'submitted' | 'planned' | 'in-progress' | 'released' | 'declined';
interface RoadmapItem {
  id: string;
  status: Status;
  title: string;
  details: string;
  createdAt: string;
  releasedAt: string | null;
  votes: number;
  voted: boolean;
}
interface RoadmapPage { items: RoadmapItem[]; nextCursor: string | null }

@Component({
  imports: [DatePipe, FormsModule],
  templateUrl: './roadmap.html',
})
export class Roadmap {
  private readonly api = inject(Api);
  readonly staff = inject(ActivatedRoute).snapshot.data['staff'] === true;
  private readonly path = this.staff ? '/super-admin/roadmap' : '/roadmap';
  readonly items = signal<RoadmapItem[]>([]);
  readonly next = signal<string | null>(null);
  readonly busy = signal(false);
  readonly ready = signal(false);
  readonly error = signal('');
  readonly feedback = signal('');
  readonly editing = signal<RoadmapItem | null>(null);
  readonly labels: Record<Status, string> = {
    submitted: 'Submitted', planned: 'Planned', 'in-progress': 'In progress', released: 'Released', declined: 'Declined',
  };
  readonly decisions = ['planned', 'in-progress', 'released', 'declined'] as const;
  title = '';
  details = '';
  reason = '';
  status: Status = 'planned';
  decisionReason = '';
  private draft: { title: string; details: string; reason: string; operationId: string } | null = null;

  constructor() { void this.execute(() => this.load()); }

  private async load(cursor?: string) {
    const suffix = cursor ? '?before=' + encodeURIComponent(cursor) : '';
    const page = await this.api.get<RoadmapPage>(this.path + suffix);
    this.items.update(items => cursor ? [...items, ...page.items] : page.items);
    this.next.set(page.nextCursor);
    this.ready.set(true);
  }

  async more() {
    const cursor = this.next();
    if (cursor) await this.execute(() => this.load(cursor));
  }

  async submit() {
    const title = this.title.trim(), details = this.details.trim(), reason = this.reason.trim();
    if (title.length < 3 || !details || (this.staff && reason.length < 12)) return;
    await this.execute(async () => {
      if (!this.draft || this.draft.title !== title || this.draft.details !== details || this.draft.reason !== reason)
        this.draft = { title, details, reason, operationId: crypto.randomUUID() };
      await this.api.post(this.path, this.draft);
      this.title = '';
      this.details = '';
      this.reason = '';
      this.draft = null;
      this.feedback.set(this.staff ? 'Roadmap item added.' : 'Suggestion submitted for review.');
      await this.load();
    });
  }

  async vote(item: RoadmapItem) {
    await this.execute(async () => {
      await this.api.put(this.path + '/' + item.id + '/vote', { vote: !item.voted });
      this.items.update(items => items.map(entry => entry.id === item.id
        ? { ...entry, voted: !item.voted, votes: Math.max(0, entry.votes + (item.voted ? -1 : 1)) } : entry));
    });
  }

  edit(item: RoadmapItem) {
    this.status = item.status === 'submitted' ? 'planned' : item.status;
    this.decisionReason = '';
    this.editing.set(item);
  }

  async decide(item: RoadmapItem) {
    if (this.decisionReason.trim().length < 12) return;
    await this.execute(async () => {
      await this.api.patch(this.path + '/' + item.id, { status: this.status, reason: this.decisionReason.trim() });
      this.editing.set(null);
      this.feedback.set('Roadmap status updated.');
      await this.load();
    });
  }

  private async execute(work: () => Promise<void>) {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    this.feedback.set('');
    try { await work(); }
    catch (error) { this.error.set(errorMessage(error)); }
    finally { this.busy.set(false); }
  }
}
