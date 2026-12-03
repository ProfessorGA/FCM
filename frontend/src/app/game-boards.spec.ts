import { TestBed } from '@angular/core/testing';
import { describe, expect, it, vi } from 'vitest';
import { ReactionChallenge } from './reaction-challenge';
import { StrategyBoard } from './strategy-board';
import { SudokuBoard } from './sudoku-board';
import { TypingChallenge } from './typing-challenge';

function button(root: HTMLElement, label: string) {
  return Array.from(root.querySelectorAll('button')).find(item =>
    item.textContent?.trim() === label || item.getAttribute('aria-label') === label)!;
}

describe('V2 games boards', () => {
  it('uses server chess hints and sends an explicit promotion piece', () => {
    const fixture = TestBed.createComponent(StrategyBoard);
    const squares = Array(64).fill(0);
    squares[12] = 1;
    const moves = ['queen', 'rook', 'bishop', 'knight'].map(promotion => ({
      from: 12, to: 4, index: 12 * 64 + 4, promotion,
    }));
    fixture.componentRef.setInput('position', { squares, moves, isCheck: false, canClaimDraw: false });
    fixture.componentRef.setInput('chess', true);
    fixture.componentRef.setInput('seat', 0);
    fixture.componentRef.setInput('canPlay', true);
    const sent = vi.fn();
    fixture.componentInstance.commitMove.subscribe(sent);
    fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;
    expect(button(root, 'e8, empty').disabled).toBe(true);
    button(root, 'e7, White Pawn').click();
    fixture.detectChanges();
    button(root, 'e8, empty').click();
    fixture.detectChanges();
    expect(sent).not.toHaveBeenCalled();
    button(root, 'knight').click();
    expect(sent).toHaveBeenCalledWith({ action: 'board-move', index: 772, text: 'knight' });
  });

  it('holds Sudoku note entry to editable squares and submits the selected note', () => {
    const fixture = TestBed.createComponent(SudokuBoard);
    const values = [1, ...Array(80).fill(0)];
    fixture.componentRef.setInput('position', {
      difficulty: 'easy', givens: values, values, notes: Array(81).fill(0), hintsUsed: 0,
    });
    fixture.componentRef.setInput('canPlay', true);
    const sent = vi.fn();
    fixture.componentInstance.commitMove.subscribe(sent);
    fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;
    button(root, 'Row 1, column 1, 1, clue').click();
    fixture.detectChanges();
    expect(button(root, 'Reveal hint').disabled).toBe(true);
    button(root, 'Row 1, column 2, empty').click();
    button(root, 'Notes off').click();
    fixture.detectChanges();
    const keypad = root.querySelector<HTMLElement>('.sudoku-numbers')!;
    button(keypad, '7').click();
    expect(sent).toHaveBeenCalledWith({ action: 'note', index: 17 });
  });

  it('displays the typing passage only after the server opens the round', () => {
    const fixture = TestBed.createComponent(TypingChallenge);
    fixture.componentRef.setInput('round', { startsAt: new Date().toISOString(), prompt: null, results: [] });
    fixture.componentRef.setInput('startsIn', 2);
    fixture.componentRef.setInput('canSubmit', false);
    fixture.componentRef.setInput('complete', false);
    fixture.componentRef.setInput('mySlot', 0);
    fixture.componentRef.setInput('players', []);
    fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;
    expect(root.textContent).toContain('Starts in 2 s');
    expect(root.querySelector('textarea')).toBeNull();
    fixture.componentRef.setInput('round', { startsAt: new Date().toISOString(), prompt: 'Original test passage.', results: [] });
    fixture.componentRef.setInput('canSubmit', true);
    fixture.detectChanges();
    expect(root.textContent).toContain('Original test passage.');
    expect(root.querySelector<HTMLTextAreaElement>('textarea')?.readOnly).toBe(false);
  });

  it('lets the server adjudicate a reaction pressed before its signal', () => {
    const fixture = TestBed.createComponent(ReactionChallenge);
    fixture.componentRef.setInput('round', { results: [] });
    fixture.componentRef.setInput('players', [{ slot: 0, nickname: 'Player' }]);
    fixture.componentRef.setInput('ready', false);
    fixture.componentRef.setInput('canSubmit', true);
    fixture.componentRef.setInput('complete', false);
    fixture.componentRef.setInput('mySlot', 0);
    const sent = vi.fn();
    fixture.componentInstance.react.subscribe(sent);
    fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;
    expect(root.textContent).toContain('Wait for Go');
    button(root, 'React').click();
    expect(sent).toHaveBeenCalledOnce();
    fixture.componentRef.setInput('round', { results: [{ slot: 0, elapsedMs: null, falseStart: true }] });
    fixture.componentRef.setInput('complete', true);
    fixture.detectChanges();
    expect(root.textContent).toContain('False start');
  });
});
