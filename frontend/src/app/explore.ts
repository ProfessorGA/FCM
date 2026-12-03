import { DatePipe } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Api, errorMessage, query } from './core';

interface Person { id: string; username: string; displayName: string }
interface Post {
  id: string; author: Person; kind: string; audience: string; body: string; createdAt: string;
  own: boolean; saved: boolean; myReaction: string | null; commentCount: number; reactionCount: number;
}
interface Comment { id: string; author: Person; body: string; createdAt: string; own: boolean }
interface Page<T> { items: T[]; nextCursor: string | null }
interface Operation { input: string; id: string }

@Component({
  selector: 'fcm-explore',
  imports: [DatePipe, FormsModule],
  templateUrl: './explore.html',
  styleUrl: './community.css',
})
export class Explore {
  private readonly api = inject(Api);
  readonly kinds = [
    { id: 'moment', label: 'Moment' }, { id: 'joke', label: 'Joke' }, { id: 'fact', label: 'Fact' },
    { id: 'mini-blog', label: 'Mini blog' }, { id: 'memory', label: 'Memory' },
  ];
  readonly reactions = [
    { id: 'like', label: 'Like' }, { id: 'love', label: 'Love' }, { id: 'laugh', label: 'Laugh' },
  ];
  readonly items = signal<Post[]>([]);
  readonly nextCursor = signal<string | null>(null);
  readonly savedOnly = signal(false);
  readonly busy = signal(false);
  readonly error = signal('');
  readonly message = signal('');
  readonly thread = signal<string | null>(null);
  readonly comments = signal<Comment[]>([]);
  readonly commentsCursor = signal<string | null>(null);
  readonly reportPost = signal<string | null>(null);
  readonly deletePost = signal<string | null>(null);
  readonly draft = { body: '', audience: 'friends', kind: 'moment' };
  commentBody = '';
  reportReason = '';
  private draftOperation?: Operation;
  private commentOperation?: Operation;

  constructor() { void this.refresh(); }

  kindLabel(kind: string) { return this.kinds.find(item => item.id === kind)?.label ?? kind; }

  setTab(saved: boolean) {
    return this.run(async () => {
      this.savedOnly.set(saved);
      this.thread.set(null);
      this.reportPost.set(null);
      this.deletePost.set(null);
      await this.load();
    });
  }

  refresh(more = false) { return this.run(() => this.load(more ? this.nextCursor() : null)); }

  publish() {
    if (!this.draft.body.trim()) return;
    return this.run(async () => {
      const input = { ...this.draft, body: this.draft.body.trim() };
      this.draftOperation = this.operation(this.draftOperation, JSON.stringify(input));
      await this.api.post('/explore/posts', { ...input, operationId: this.draftOperation.id });
      this.draftOperation = undefined;
      this.draft.body = '';
      this.savedOnly.set(false);
      await this.load();
      this.message.set('Posted to Explore.');
    });
  }

  changeAudience(post: Post, audience: string) {
    return this.run(async () => {
      await this.api.patch(this.path(post) + '/audience', { audience });
      this.patchPost(post.id, item => ({ ...item, audience }));
    });
  }

  react(post: Post, reaction: string) {
    const kind = post.myReaction === reaction ? null : reaction;
    return this.run(async () => {
      await this.api.put(this.path(post) + '/reaction', { kind });
      this.patchPost(post.id, item => ({ ...item, myReaction: kind,
        reactionCount: item.reactionCount + Number(!!kind) - Number(!!item.myReaction) }));
    });
  }

  save(post: Post) {
    const saved = !post.saved;
    return this.run(async () => {
      await this.api.put(this.path(post) + '/save', { saved });
      if (!saved && this.savedOnly()) this.items.update(items => items.filter(item => item.id !== post.id));
      else this.patchPost(post.id, item => ({ ...item, saved }));
    });
  }

  openComments(post: Post) {
    if (this.thread() === post.id) {
      this.thread.set(null);
      return;
    }
    return this.run(async () => {
      this.thread.set(post.id);
      this.comments.set([]);
      this.commentsCursor.set(null);
      this.commentBody = '';
      this.commentOperation = undefined;
      await this.loadComments(post);
    });
  }

  olderComments(post: Post) { return this.run(() => this.loadComments(post, this.commentsCursor())); }

  addComment(post: Post) {
    const body = this.commentBody.trim();
    if (!body) return;
    return this.run(async () => {
      this.commentOperation = this.operation(this.commentOperation, post.id + '\n' + body);
      const result = await this.api.post<{ id: string }>(this.path(post) + '/comments', {
        body, operationId: this.commentOperation.id,
      });
      if (!this.comments().some(comment => comment.id === result.id))
        this.patchPost(post.id, item => ({ ...item, commentCount: item.commentCount + 1 }));
      this.commentBody = '';
      this.commentOperation = undefined;
      await this.loadComments(post);
    });
  }

  removeComment(post: Post, comment: Comment) {
    return this.run(async () => {
      await this.api.delete(this.path(post) + '/comments/' + comment.id);
      this.comments.update(items => items.filter(item => item.id !== comment.id));
      this.patchPost(post.id, item => ({ ...item, commentCount: Math.max(0, item.commentCount - 1) }));
    });
  }

  openReport(post: Post) {
    this.reportReason = '';
    this.reportPost.set(post.id);
  }

  report(post: Post) {
    return this.run(async () => {
      await this.api.post(this.path(post) + '/report', { reason: this.reportReason.trim() });
      this.reportPost.set(null);
      this.message.set('Report sent for review.');
    });
  }

  remove(post: Post) {
    if (this.deletePost() !== post.id) return;
    return this.run(async () => {
      await this.api.delete(this.path(post));
      this.items.update(items => items.filter(item => item.id !== post.id));
      this.deletePost.set(null);
      this.message.set('Post deleted.');
    });
  }

  private async load(before: string | null = null) {
    const page = await this.api.get<Page<Post>>('/explore/posts' + query({ saved: this.savedOnly() ? 'true' : null, before }));
    this.items.update(previous => before ? [...previous, ...page.items.filter(item => !previous.some(old => old.id === item.id))] : page.items);
    this.nextCursor.set(page.nextCursor);
  }

  private async loadComments(post: Post, before: string | null = null) {
    const page = await this.api.get<Page<Comment>>(this.path(post) + '/comments' + query({ before }));
    this.comments.update(previous => before ? [...previous, ...page.items] : page.items);
    this.commentsCursor.set(page.nextCursor);
  }

  private path(post: Post) { return '/explore/posts/' + post.id; }
  private operation(previous: Operation | undefined, input: string): Operation {
    return previous?.input === input ? previous : { input, id: crypto.randomUUID() };
  }
  private patchPost(id: string, change: (post: Post) => Post) {
    this.items.update(items => items.map(item => item.id === id ? change(item) : item));
  }

  private async run(work: () => Promise<void>) {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    this.message.set('');
    try { await work(); }
    catch (error) { this.error.set(errorMessage(error, 'Explore is unavailable. Please try again.')); }
    finally { this.busy.set(false); }
  }
}
