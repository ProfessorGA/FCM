import { ChangeDetectionStrategy, Component, computed, input, output, signal } from '@angular/core';

interface BoardMove { from: number; to: number; index: number; promotion?: string | null }
export interface StrategyPosition {
  squares: number[];
  moves: BoardMove[];
  forcedSquare?: number | null;
  isCheck: boolean;
  canClaimDraw: boolean;
  result?: string | null;
}
export interface GameBoardAction { action: string; index?: number; text?: string }

const chessPieces = ['', 'Pawn', 'Knight', 'Bishop', 'Rook', 'Queen', 'King'];
const lightGlyphs = ['', '♙', '♘', '♗', '♖', '♕', '♔'];
const darkGlyphs = ['', '♟', '♞', '♝', '♜', '♛', '♚'];

@Component({
  selector: 'fcm-strategy-board',
  templateUrl: './strategy-board.html',
  styleUrl: './strategy-board.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class StrategyBoard {
  readonly position = input.required<StrategyPosition>();
  readonly chess = input.required<boolean>();
  readonly seat = input.required<number>();
  readonly canPlay = input.required<boolean>();
  readonly commitMove = output<GameBoardAction>();
  private readonly origin = signal<number | null>(null);
  private readonly destination = signal<number | null>(null);
  readonly order = computed(() => Array.from({ length: 64 }, (_, square) => this.seat() === 1 ? 63 - square : square));
  readonly selected = computed(() => this.position().forcedSquare ?? this.origin());
  readonly available = computed(() => this.canPlay() ? this.position().moves : []);
  readonly sources = computed(() => new Set(this.available().map(move => move.from)));
  readonly targets = computed(() => new Set(this.available().filter(move => move.from === this.selected()).map(move => move.to)));
  readonly promotions = computed(() => this.available().filter(move => move.from === this.selected()
    && move.to === this.destination() && !!move.promotion));

  choose(square: number) {
    if (!this.canPlay()) return;
    const playable = this.available().filter(move => move.from === this.selected() && move.to === square);
    if (playable.length > 1) {
      this.destination.set(square);
      return;
    }
    if (playable[0]) {
      this.submit(playable[0]);
      return;
    }
    if (!this.sources().has(square)) return;
    this.destination.set(null);
    this.origin.set(this.origin() === square ? null : square);
  }

  submit(move: BoardMove) {
    this.destination.set(null);
    this.origin.set(null);
    this.commitMove.emit({ action: 'board-move', index: move.index, text: move.promotion ?? undefined });
  }

  cancelPromotion() { this.destination.set(null); }
  claimDraw() { this.commitMove.emit({ action: 'claim-draw' }); }
  file(square: number) { return 'abcdefgh'[square % 8]; }
  rank(square: number) { return 8 - Math.trunc(square / 8); }
  dark(square: number) { return (Math.trunc(square / 8) + square % 8) % 2 === 1; }

  label(square: number, piece: number) {
    const coordinate = this.file(square) + this.rank(square);
    if (!piece) return coordinate + ', empty';
    const name = this.chess() ? chessPieces[Math.abs(piece)] : Math.abs(piece) === 2 ? 'king' : 'checker';
    const side = this.chess() ? (piece > 0 ? 'White' : 'Black') : (piece > 0 ? 'Red' : 'Ivory');
    return coordinate + ', ' + side + ' ' + name;
  }

  glyph(piece: number) {
    if (!piece) return '';
    if (this.chess()) return (piece > 0 ? lightGlyphs : darkGlyphs)[Math.abs(piece)];
    return Math.abs(piece) === 2 ? 'K' : '●';
  }
}
