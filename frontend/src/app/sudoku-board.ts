import { ChangeDetectionStrategy, Component, computed, input, output, signal } from '@angular/core';
import type { GameBoardAction } from './strategy-board';

export interface SudokuPosition {
  difficulty: string | null;
  givens: number[];
  values: number[];
  notes: number[];
  hintsUsed: number;
}

const positions = Array.from({ length: 81 }, (_, index) => index);

function box(index: number) {
  return Math.trunc(index / 27) * 3 + Math.trunc(index % 9 / 3);
}

@Component({
  selector: 'fcm-sudoku-board',
  templateUrl: './sudoku-board.html',
  styleUrl: './sudoku-board.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class SudokuBoard {
  readonly position = input.required<SudokuPosition>();
  readonly canPlay = input.required<boolean>();
  readonly commitMove = output<GameBoardAction>();
  readonly selected = signal<number | null>(null);
  readonly notesMode = signal(false);
  readonly levels = ['Easy', 'Standard', 'Hard'];
  readonly digits = Array.from({ length: 9 }, (_, index) => index + 1);
  readonly editable = computed(() => {
    const square = this.selected();
    return this.canPlay() && square !== null && this.position().givens[square] === 0;
  });
  readonly conflicts = computed(() => {
    const values = this.position().values;
    return new Set(positions.filter(index => values[index] && positions.some(other =>
      index !== other && values[index] === values[other] && this.peers(index, other))));
  });

  start(index: number) { this.commitMove.emit({ action: 'set-level', index }); }

  digit(digit: number) {
    const square = this.selected();
    if (square === null || !this.editable()) return;
    if (digit !== 0 && this.notesMode()) {
      if (this.position().values[square] !== 0) return;
      this.commitMove.emit({ action: 'note', index: square * 10 + digit });
    } else {
      this.commitMove.emit({ action: 'digit', index: square * 10 + digit });
    }
  }

  hint() {
    const index = this.selected();
    if (index !== null && this.editable()) this.commitMove.emit({ action: 'hint', index });
  }

  keyPressed(event: KeyboardEvent) {
    if (event.altKey || event.ctrlKey || event.metaKey || event.isComposing || !this.editable()) return;
    if (/^[1-9]$/.test(event.key)) {
      event.preventDefault();
      this.digit(Number(event.key));
    } else if (event.key === 'Backspace' || event.key === 'Delete') {
      event.preventDefault();
      this.digit(0);
    }
  }

  peers(index: number, other: number) {
    return Math.trunc(index / 9) === Math.trunc(other / 9) || index % 9 === other % 9 || box(index) === box(other);
  }

  hasNote(index: number, digit: number) {
    return (this.position().notes[index] & (1 << digit)) !== 0;
  }

  label(index: number) {
    const position = this.position();
    const value = position.values[index];
    const notes = this.digits.filter(digit => this.hasNote(index, digit));
    return 'Row ' + (Math.trunc(index / 9) + 1) + ', column ' + (index % 9 + 1)
      + (value ? ', ' + value : notes.length ? ', notes ' + notes.join(', ') : ', empty')
      + (position.givens[index] ? ', clue' : '') + (this.conflicts().has(index) ? ', conflict' : '');
  }
}
