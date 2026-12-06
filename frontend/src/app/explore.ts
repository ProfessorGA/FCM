import { DatePipe } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, computed, DestroyRef, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Api, errorMessage, query } from './core';
import { maximumPhotoInput, preparePhoto } from './prepare-photo';

interface Person { id: string; username: string; displayName: string }
interface PollChoice { id: string; label: string; votes: number; selected: boolean }
interface InterestSpace { id: string; owner: Person; title: string; description: string; own: boolean }
interface Post {
  id: string; author: Person; kind: string; audience: string; body: string; createdAt: string;
  own: boolean; saved: boolean; myReaction: string | null; commentCount: number; reactionCount: number;
  expiresAt?: string | null; photoExpiresAt?: string | null; pollClosesAt?: string | null; poll?: PollChoice[];
}
interface Comment { id: string; author: Person; body: string; createdAt: string; own: boolean }
interface Page<T> { items: T[]; nextCursor: string | null }
interface Operation { input: string; id: string }
interface PhotoQuote { version: string; coins: number }
interface PhotoDraft { data: Blob; url: string; localId: string; quote: PhotoQuote }
interface PhotoReservation { uploadId: string; committed: boolean }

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
    { id: 'poll', label: 'Poll' }, { id: 'story', label: '24-hour story' }, { id: 'photo', label: 'Photo' },
  ];
  readonly reactions = [
    { id: 'like', label: 'Like' }, { id: 'love', label: 'Love' }, { id: 'laugh', label: 'Laugh' },
  ];
  readonly items = signal<Post[]>([]);
  readonly nextCursor = signal<string | null>(null);
  readonly savedOnly = signal(false);
  readonly spaces = signal<InterestSpace[]>([]);
  readonly spaceId = signal<string | null>(null);
  readonly space = computed(() => this.spaces().find(item => item.id === this.spaceId()));
  readonly spaceForm = signal(false);
  readonly confirmArchive = signal(false);
  readonly busy = signal(false);
  readonly error = signal('');
  readonly message = signal('');
  readonly thread = signal<string | null>(null);
  readonly comments = signal<Comment[]>([]);
  readonly commentsCursor = signal<string | null>(null);
  readonly reportPost = signal<string | null>(null);
  readonly deletePost = signal<string | null>(null);
  readonly draft = { body: '', audience: 'friends', kind: 'moment' };
  readonly photoCapability = signal<{ enabled: boolean; retentionHours: number } | null>(null);
  readonly photoDraft = signal<PhotoDraft | null>(null);
  readonly unavailablePhotos = signal<ReadonlySet<string>>(new Set());
  pollOptions = ['', ''];
  readonly spaceDraft = { title: '', description: '' };
  private spaceOperation?: Operation;
  commentBody = '';
  reportReason = '';
  private draftOperation?: Operation;
  private photoReservation?: { uploadId: string; operationId: string };
  private commentOperation?: Operation;
  private destroyed = false;

  constructor() {
    void this.refresh();
    void this.api.get<{ enabled: boolean; retentionHours: number }>('/explore/photos')
      .then(features => this.photoCapability.set(features), () => undefined);
    inject(DestroyRef).onDestroy(() => {
      this.destroyed = true;
      this.releasePhoto();
    });
  }

  kindLabel(kind: string) { return this.kinds.find(item => item.id === kind)?.label ?? kind; }

  setTab(saved: boolean) {
    return this.run(async () => {
      this.savedOnly.set(saved);
      this.spaceId.set(null);
      this.thread.set(null);
      this.reportPost.set(null);
      this.deletePost.set(null);
      await this.load();
    });
  }

  refresh(more = false) {
    return this.run(async () => {
      if (!more) await this.loadSpaces();
      if (this.spaceId() && !this.space()) this.spaceId.set(null);
      await this.load(more ? this.nextCursor() : null);
    });
  }

  selectSpace(id: string) {
    return this.run(async () => {
      this.spaceId.set(id);
      this.savedOnly.set(false);
      this.thread.set(null);
      this.confirmArchive.set(false);
      await this.load();
    });
  }

  createSpace() {
    return this.run(async () => {
      const input = { title: this.spaceDraft.title.trim(), description: this.spaceDraft.description.trim() };
      this.spaceOperation = this.operation(this.spaceOperation, JSON.stringify(input));
      const created = await this.api.post<{ id: string }>('/explore/spaces', { ...input, operationId: this.spaceOperation.id });
      this.spaceForm.set(false);
      this.spaceDraft.title = this.spaceDraft.description = '';
      this.spaceOperation = undefined;
      this.spaceId.set(created.id);
      this.savedOnly.set(false);
      this.thread.set(null);
      await this.loadSpaces();
      await this.load();
    });
  }

  archiveSpace(space: InterestSpace) {
    return this.run(async () => {
      await this.api.post('/explore/spaces/' + space.id + '/archive');
      this.confirmArchive.set(false);
      this.spaceId.set(null);
      await this.loadSpaces();
      await this.load();
    });
  }

  publish() {
    if (!this.draft.body.trim()) return;
    return this.run(async () => {
      const options = this.draft.kind === 'poll' ? this.pollOptions.map(option => option.trim()) : undefined;
      const input = { ...this.draft, body: this.draft.body.trim(), options, spaceId: this.spaceId() };
      if (input.kind === 'photo') await this.publishPhoto(input.body, input.audience, input.spaceId);
      else {
        this.draftOperation = this.operation(this.draftOperation, JSON.stringify(input));
        await this.api.post('/explore/posts', { ...input, operationId: this.draftOperation.id });
      }
      this.draftOperation = undefined;
      this.draft.body = '';
      this.pollOptions = ['', ''];
      this.savedOnly.set(false);
      await this.load();
      this.message.set('Posted to Explore.');
    });
  }

  changeKind(kind: string) {
    this.draft.kind = kind;
    if (kind !== 'photo') this.discardPhoto();
  }

  choosePhoto(input: HTMLInputElement) {
    const file = input.files?.[0];
    input.value = '';
    if (!file || this.busy()) return;
    if (file.size > maximumPhotoInput) { this.error.set('Choose a photo of at most 20 MB to prepare.'); return; }
    return this.run(async () => {
      const data = await preparePhoto(file);
      const quote = await this.api.post<PhotoQuote>('/wallet/quote', { feature: 'photo' });
      if (this.destroyed) return;
      this.discardPhoto();
      this.photoDraft.set({ data, url: URL.createObjectURL(data), localId: crypto.randomUUID(), quote });
    });
  }

  discardPhoto() {
    this.cancelPhotoReservation();
    this.releasePhoto();
  }

  photoUrl(post: Post) { return this.api.origin + '/api/v1' + this.path(post) + '/photo'; }
  photoExpired(post: Post) { return !!post.photoExpiresAt && Date.parse(post.photoExpiresAt) <= Date.now(); }
  markPhotoUnavailable(id: string) { this.unavailablePhotos.update(current => new Set([...current, id])); }

  private async publishPhoto(caption: string, audience: string, spaceId: string | null) {
    const photo = this.photoDraft();
    if (!photo) throw new Error('Choose a photo to publish.');
    const input = { caption, audience, spaceId, bytes: photo.data.size, quoteVersion: photo.quote.version };
    this.draftOperation = this.operation(this.draftOperation, JSON.stringify({ ...input, photo: photo.localId }));
    if (this.photoReservation?.operationId !== this.draftOperation.id) this.cancelPhotoReservation();
    try {
      const response = await this.api.post<PhotoReservation>('/explore/photo-uploads', { ...input, operationId: this.draftOperation.id });
      if (!response.committed) {
        this.photoReservation = { uploadId: response.uploadId, operationId: this.draftOperation.id };
        await this.api.put('/explore/photo-uploads/' + response.uploadId, photo.data);
      }
      this.photoReservation = undefined;
      this.releasePhoto();
    } catch (error) {
      if (error instanceof HttpErrorResponse && error.status === 409 && error.error?.title?.startsWith('The price changed.')) {
        const quote = await this.api.post<PhotoQuote>('/wallet/quote', { feature: 'photo' });
        this.cancelPhotoReservation();
        if (!this.destroyed) this.photoDraft.set({ ...photo, quote });
      }
      throw error;
    }
  }

  private releasePhoto() {
    const photo = this.photoDraft();
    if (photo) URL.revokeObjectURL(photo.url);
    this.photoDraft.set(null);
  }

  private cancelPhotoReservation() {
    const reservation = this.photoReservation;
    this.photoReservation = undefined;
    if (reservation) void this.api.delete('/explore/photo-uploads/' + reservation.uploadId).catch(() => undefined);
  }

  addPollChoice() { if (this.pollOptions.length < 5) this.pollOptions.push(''); }

  removePollChoice(index: number) { if (this.pollOptions.length > 2) this.pollOptions.splice(index, 1); }

  isOpen(post: Post) { return !!post.pollClosesAt && new Date(post.pollClosesAt).getTime() > Date.now(); }

  vote(post: Post, choice: PollChoice) {
    return this.run(async () => {
      const optionId = choice.selected ? null : choice.id;
      await this.api.put(this.path(post) + '/vote', { optionId });
      this.patchPost(post.id, item => ({ ...item, poll: item.poll?.map(option => ({
        ...option, selected: option.id === optionId,
        votes: option.votes + Number(option.id === optionId) - Number(option.selected),
      })) }));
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
    const page = await this.api.get<Page<Post>>('/explore/posts' + query({
      saved: this.savedOnly() ? 'true' : null, space: this.spaceId(), before,
    }));
    this.items.update(previous => before ? [...previous, ...page.items.filter(item => !previous.some(old => old.id === item.id))] : page.items);
    this.nextCursor.set(page.nextCursor);
  }

  private async loadSpaces() { this.spaces.set(await this.api.get<InterestSpace[]>('/explore/spaces')); }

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
