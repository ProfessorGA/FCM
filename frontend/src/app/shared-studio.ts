import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, effect, ElementRef, inject, signal, viewChild } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute } from '@angular/router';
import { Api, errorMessage } from './core';
import { Realtime } from './realtime';
import { StudioShare } from './studio-share';

interface Person { id: string; displayName: string; username: string }
interface BoardSummary { id: string; title: string; peer: Person | null; invited: boolean }
interface Point { x: number; y: number }
interface Ink { color: string; width: number; points: Point[] }
interface Stroke { sequence: number; ink: Ink }
interface Draft { operationId: string; ink: Ink }
interface Board { id: string; title: string; invited: boolean; readOnly: boolean; own: boolean; next: number | null; strokes: Stroke[] }

@Component({
  selector: 'fcm-shared-studio', imports: [FormsModule, StudioShare], templateUrl: './shared-studio.html',
  styles: `
    :host { display: block; margin-top: 16px; }
    .shared-layout { align-items: start; }
    .shared-canvas { display: block; width: 100%; height: auto; background: #ebefec; border: 1px solid var(--border); border-radius: 12px; touch-action: none; }
    .shared-list { padding: 0; margin: 0; list-style: none; }
    .shared-list .button { width: 100%; justify-content: space-between; text-align: start; white-space: normal; }
  `,
})
export class SharedStudio {
  private readonly api = inject(Api);
  private readonly realtime = inject(Realtime);
  private readonly route = inject(ActivatedRoute);
  private readonly surface = viewChild<ElementRef<HTMLCanvasElement>>('canvas');
  private readonly top = viewChild<ElementRef<HTMLElement>>('shared');
  readonly friends = signal<Person[]>([]);
  readonly boards = signal<BoardSummary[]>([]);
  readonly board = signal<Board | null>(null);
  readonly loading = signal(false);
  readonly saving = signal(false);
  readonly queued = signal(0);
  readonly problem = signal('');
  readonly confirmClose = signal(false);
  title = '';
  guestId = '';
  color = '#272340';
  width = 8;
  private strokes: Stroke[] = [];
  private drafts: Draft[] = [];
  private current: Ink | null = null;
  private cursor: Point | null = null;
  private pointerId: number | null = null;
  private saveTimer?: ReturnType<typeof setTimeout>;
  private syncTimer?: ReturnType<typeof setTimeout>;
  private createRequest?: { title: string; guestId: string; operationId: string };
  private destroyed = false;

  constructor() {
    const destroy = inject(DestroyRef);
    destroy.onDestroy(() => {
      this.destroyed = true;
      clearTimeout(this.saveTimer);
      clearTimeout(this.syncTimer);
    });
    destroy.onDestroy(this.realtime.syncWith(async () => { await this.refresh(); }));
    effect(() => {
      this.surface();
      this.board();
      this.render();
    });
    effect(() => {
      if (this.realtime.event()?.name !== 'StudioBoardChanged') return;
      clearTimeout(this.syncTimer);
      this.syncTimer = setTimeout(() => void this.refresh(false), 350);
    });
    void this.action(async () => {
      const [friends, boards] = await Promise.all([this.api.get<Person[]>('/studio/invitees'), this.list()]);
      this.friends.set(friends);
      this.boards.set(boards);
      const requested = this.route.snapshot.queryParamMap.get('board');
      if (requested && /^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(requested)) {
        this.top()?.nativeElement.scrollIntoView({ block: 'start' });
        await this.read(requested, true);
      }
    });
  }

  create() {
    const title = this.title.trim();
    const guestId = this.guestId;
    if (!guestId || title.length < 3 || this.queued() || this.current) return;
    return this.action(async () => {
      if (this.createRequest?.title !== title || this.createRequest.guestId !== guestId)
        this.createRequest = { title, guestId, operationId: crypto.randomUUID() };
      const response = await this.api.post<{ id: string }>('/studio/boards', this.createRequest);
      this.createRequest = undefined;
      this.title = this.guestId = '';
      this.boards.set(await this.list());
      await this.read(response.id, true);
    });
  }

  open(id: string) {
    if (this.queued() || this.current) return;
    this.confirmClose.set(false);
    return this.action(() => this.read(id, true));
  }

  refresh(full = true) {
    return this.action(async () => {
      const active = this.board();
      if (active) await this.read(active.id, full);
      else this.boards.set(await this.list());
    });
  }

  join(board: Board) {
    return this.action(async () => {
      await this.api.post(this.path(board.id) + '/join');
      await this.read(board.id, true);
      this.boards.set(await this.list());
    });
  }

  close(board: Board) {
    if (this.queued() || this.current) return;
    return this.action(async () => {
      await this.api.delete(this.path(board.id));
      this.clear();
      this.boards.set(await this.list());
    });
  }

  start(event: PointerEvent) {
    if (event.button !== 0 || this.current || !this.writable()) return;
    this.cursor = null;
    this.pointerId = event.pointerId;
    this.surface()?.nativeElement.setPointerCapture(event.pointerId);
    this.current = { color: this.color, width: this.width, points: [this.point(event)] };
    this.render();
  }

  move(event: PointerEvent) {
    if (event.pointerId === this.pointerId && this.current) this.add(this.point(event));
  }

  stop(event: PointerEvent) {
    if (event.pointerId !== this.pointerId) return;
    this.pointerId = null;
    this.finish();
  }

  handleKey(event: KeyboardEvent) {
    if (!this.writable() || this.pointerId !== null) return;
    const steps: Record<string, Point> = { ArrowLeft: { x: -15, y: 0 }, ArrowRight: { x: 15, y: 0 },
      ArrowUp: { x: 0, y: -15 }, ArrowDown: { x: 0, y: 15 } };
    const step = steps[event.key];
    if (!step && ![' ', 'Escape'].includes(event.key)) return;
    event.preventDefault();
    const cursor = this.cursor ?? { x: 500, y: 500 };
    if (step) {
      this.cursor = { x: this.bound(cursor.x + step.x), y: this.bound(cursor.y + step.y) };
      if (this.current) this.add(this.cursor);
    } else if (event.key === 'Escape') this.current = null;
    else if (this.current) this.finish();
    else this.current = { color: this.color, width: this.width, points: [cursor] };
    this.cursor ??= cursor;
    this.render();
  }

  finishKeyboardStroke() {
    if (this.pointerId === null) this.finish();
    this.cursor = null;
    this.render();
  }

  discard() {
    if (this.saving()) return;
    this.drafts = [];
    this.queued.set(0);
    this.problem.set('');
    this.render();
  }

  async send() {
    clearTimeout(this.saveTimer);
    const board = this.board();
    if (!board || !this.drafts.length || this.saving() || this.loading() || this.destroyed) return;
    this.saving.set(true);
    this.problem.set('');
    try {
      const batch = this.drafts.slice(0, 8);
      await this.api.post(this.path(board.id) + '/strokes', batch);
      await this.read(board.id, false);
      this.drafts = this.drafts.slice(batch.length);
      this.queued.set(this.drafts.length);
      this.render();
      if (this.queued()) this.schedule();
    } catch (error) { this.handle(error, board.id); }
    finally { this.saving.set(false); }
  }

  download() {
    const canvas = this.surface()?.nativeElement;
    if (!canvas) return;
    const link = document.createElement('a');
    link.download = 'fcm-shared-drawing.png';
    link.href = canvas.toDataURL('image/png');
    link.click();
  }

  private async action(work: () => Promise<void>) {
    if (this.loading() || this.saving() || this.destroyed) return;
    this.loading.set(true);
    this.problem.set('');
    try { await work(); }
    catch (error) { this.handle(error); }
    finally {
      this.loading.set(false);
      if (this.queued() && !this.problem()) this.schedule();
    }
  }

  private handle(error: unknown, boardId = this.board()?.id) {
    if (error instanceof HttpErrorResponse && (error.status === 403 || error.status === 404) && boardId) {
      this.clear();
      this.boards.update(boards => boards.filter(board => board.id !== boardId));
      this.problem.set('This shared board is no longer available.');
    } else this.problem.set(errorMessage(error, 'The shared board could not be updated.'));
  }

  private clear() {
    clearTimeout(this.saveTimer);
    this.board.set(null);
    this.confirmClose.set(false);
    this.queued.set(0);
    this.strokes = [];
    this.drafts = [];
    this.current = null;
    this.cursor = null;
    this.pointerId = null;
  }

  private list() { return this.api.get<BoardSummary[]>('/studio/boards'); }
  private path(id: string) { return '/studio/boards/' + id; }

  private async read(id: string, reset: boolean) {
    const strokes = reset || this.board()?.id !== id ? [] : this.strokes.slice();
    let after = strokes.at(-1)?.sequence ?? 0;
    let page: Board;
    do {
      page = await this.api.get<Board>(this.path(id) + '?after=' + after);
      strokes.push(...page.strokes);
      if (page.next !== null) after = page.next;
    } while (page.next !== null && !this.destroyed);
    if (this.destroyed) return;
    this.strokes = strokes;
    this.board.set(page);
    this.render();
  }

  private writable() { return !this.loading() && this.board()?.readOnly === false && this.drafts.length < 24; }

  private point(event: PointerEvent): Point {
    const rect = this.surface()?.nativeElement.getBoundingClientRect();
    if (!rect) return { x: 0, y: 0 };
    return { x: this.bound((event.clientX - rect.left) / rect.width * 1000), y: this.bound((event.clientY - rect.top) / rect.height * 1000) };
  }

  private bound(value: number) { return Math.min(1000, Math.max(0, Math.round(value))); }

  private add(point: Point) {
    const stroke = this.current;
    if (!stroke) return;
    const last = stroke.points.at(-1)!;
    if (Math.abs(last.x - point.x) + Math.abs(last.y - point.y) < 3) return;
    stroke.points.push(point);
    if (stroke.points.length === 48) {
      this.finish();
      if (this.writable()) this.current = { ...stroke, points: [point] };
    }
    this.render();
  }

  private finish() {
    if (!this.current) return;
    this.drafts.push({ operationId: crypto.randomUUID(), ink: this.current });
    this.current = null;
    this.queued.set(this.drafts.length);
    this.schedule();
    this.render();
  }

  private schedule() {
    clearTimeout(this.saveTimer);
    this.saveTimer = setTimeout(() => void this.send(), 500);
  }

  private render() {
    const ctx = this.surface()?.nativeElement.getContext('2d');
    if (!ctx) return;
    const width = ctx.canvas.width;
    const height = ctx.canvas.height;
    ctx.fillStyle = '#ebefec';
    ctx.fillRect(0, 0, width, height);
    const ink = [...this.strokes.map(stroke => stroke.ink), ...this.drafts.map(draft => draft.ink)];
    if (this.current) ink.push(this.current);
    for (const stroke of ink) {
      const first = stroke.points[0];
      ctx.strokeStyle = stroke.color;
      ctx.lineWidth = stroke.width;
      ctx.lineCap = 'round';
      ctx.lineJoin = 'round';
      ctx.beginPath();
      ctx.moveTo(first.x * width / 1000, first.y * height / 1000);
      if (stroke.points.length === 1) ctx.lineTo(first.x * width / 1000 + .01, first.y * height / 1000);
      for (const point of stroke.points.slice(1)) ctx.lineTo(point.x * width / 1000, point.y * height / 1000);
      ctx.stroke();
    }
    if (this.cursor) {
      ctx.strokeStyle = '#272340';
      ctx.lineWidth = 1;
      ctx.beginPath();
      ctx.arc(this.cursor.x * width / 1000, this.cursor.y * height / 1000, 6, 0, Math.PI * 2);
      ctx.stroke();
    }
  }
}
