import { Component, computed, input, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import type { GameBoardAction } from './strategy-board';

export interface DrawingGameView {
  round: number; totalRounds: number; drawer: number; word?: string | null; letters: number;
  strokes: string[]; attempts: number; previousAnswer?: string | null; previousWinner?: number | null;
}

@Component({
  selector: 'fcm-drawing-game',
  imports: [FormsModule],
  template: `
    <section class="stack-tight" aria-label="Draw and Guess">
      <div class="row row-spaced"><strong>Round {{board().round}} of {{board().totalRounds}}</strong>
        @if (board().word; as prompt) { <span class="pill">Draw {{prompt}}</span> }
        @else { <span class="pill">{{board().letters}} letters</span> }
      </div>
      <svg viewBox="0 0 1000 1000" role="img" aria-label="Drawing board"
        [class.can-draw]="drawing()" (pointerdown)="start($event)" (pointermove)="extend($event)"
        (pointerup)="finish()" (pointercancel)="cancel()" (lostpointercapture)="cancel()">
        @for (stroke of board().strokes; track $index) { <polyline [attr.points]="stroke" /> }
        @if (preview()) { <polyline [attr.points]="preview()" /> }
      </svg>
      @if (board().previousAnswer; as answer) { <p class="muted">Previous word was {{answer}}.</p> }
      @if (drawing()) {
        <div class="row">
          <button class="button" type="button" (click)="move.emit({ action: 'clear-ink' })" [disabled]="!board().strokes.length">Clear drawing</button>
          @if (solo()) { <button class="button button-primary" type="button" (click)="move.emit({action: 'next-drawing'})">Finish drawing</button> }
        </div>
      } @else if (canAct()) {
        <form class="row" (ngSubmit)="submit()">
          <label class="grow">Guess the word<input name="guess" [(ngModel)]="guess" maxlength="32" autocomplete="off" [disabled]="board().attempts >= 8"></label>
          <button class="button button-primary" type="submit" [disabled]="board().attempts >= 8 || !guess.trim()">Guess</button>
        </form>
        @if (board().attempts) { <p class="muted">Attempts left {{8 - board().attempts}}</p> }
      }
    </section>
  `,
  styles: `
    svg { display: block; width: min(100%, 460px); aspect-ratio: 1; margin-inline: auto; background: #f6f2e6; border: 1px solid var(--border); border-radius: 12px; }
    svg.can-draw { cursor: crosshair; touch-action: none; }
    polyline { fill: none; stroke: #272340; stroke-width: 9; stroke-linecap: round; stroke-linejoin: round; }
  `,
})
export class DrawingGame {
  readonly board = input.required<DrawingGameView>();
  readonly canAct = input.required<boolean>();
  readonly seat = input.required<number>();
  readonly solo = input.required<boolean>();
  readonly move = output<GameBoardAction>();
  readonly drawing = computed(() => this.canAct() && this.board().drawer === this.seat());
  readonly preview = signal('');
  private points: string[] = [];
  guess = '';

  start(event: PointerEvent) {
    if (!this.drawing() || event.button !== 0) return;
    (event.currentTarget as SVGElement).setPointerCapture(event.pointerId);
    this.points = [this.point(event)];
    this.preview.set(this.points[0]);
  }

  extend(event: PointerEvent) {
    if (!this.points.length || this.points.length >= 256) return;
    const point = this.point(event);
    if (this.points.at(-1) !== point) this.points.push(point);
    this.preview.set(this.points.join(' '));
  }

  finish() {
    const points = this.points;
    this.cancel();
    if (!this.drawing() || points.length < 2) return;
    const count = Math.min(points.length, 16);
    const samples = Array.from({ length: count }, (_, index) => points[Math.round(index * (points.length - 1) / (count - 1))]);
    this.move.emit({ action: 'draw-ink', text: samples.join(' ') });
  }

  cancel() { this.points = []; this.preview.set(''); }

  submit() {
    if (!this.canAct() || this.drawing() || this.board().attempts >= 8 || !/^[a-z]{1,32}$/i.test(this.guess.trim())) return;
    this.move.emit({ action: 'draw-guess', text: this.guess.trim() });
    this.guess = '';
  }

  private point(event: PointerEvent) {
    const rect = (event.currentTarget as SVGElement).getBoundingClientRect();
    const map = (value: number, size: number) => Math.max(0, Math.min(1000, Math.round(1000 * value / size)));
    return map(event.clientX - rect.left, rect.width) + ',' + map(event.clientY - rect.top, rect.height);
  }
}
