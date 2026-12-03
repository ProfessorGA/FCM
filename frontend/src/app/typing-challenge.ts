import { DecimalPipe } from '@angular/common';
import { ChangeDetectionStrategy, Component, computed, input, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';

interface TypingResult { slot: number; correctCharacters: number; accuracyBps: number; hundredthsWpm: number; elapsedMs: number }
export interface TypingRound { startsAt: string; prompt: string | null; results: TypingResult[] }

@Component({
  selector: 'fcm-typing-challenge',
  imports: [DecimalPipe, FormsModule],
  templateUrl: './typing-challenge.html',
  styleUrl: './typing-challenge.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class TypingChallenge {
  readonly round = input.required<TypingRound>();
  readonly startsIn = input.required<number>();
  readonly canSubmit = input.required<boolean>();
  readonly mySlot = input.required<number>();
  readonly players = input.required<{ slot: number; nickname: string }[]>();
  readonly complete = input.required<boolean>();
  readonly submitAttempt = output<string>();
  readonly attempt = signal('');
  readonly own = computed(() => this.round().results.find(result => result.slot === this.mySlot()));
  readonly ranked = computed(() => [...this.round().results].sort((a, b) =>
    b.correctCharacters - a.correctCharacters || b.hundredthsWpm - a.hundredthsWpm || b.accuracyBps - a.accuracyBps));

  name(slot: number) { return this.players().find(player => player.slot === slot)?.nickname ?? 'Player'; }
}
