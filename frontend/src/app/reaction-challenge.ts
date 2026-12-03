import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';

interface ReactionResult { slot: number; elapsedMs: number | null; falseStart: boolean }
export interface ReactionRound { results: ReactionResult[] }

@Component({
  selector: 'fcm-reaction-challenge',
  template: `
    <section class="reaction-game" aria-label="Reaction challenge">
      @if (!own() && !complete()) {
        <div class="reaction-state" [class.go]="ready()" role="status">
          {{ ready() ? 'Go' : 'Wait for Go' }}
        </div>
        <button type="button" class="button button-primary" [disabled]="!canSubmit()" (click)="react.emit()">React</button>
      }
      @if (own(); as result) {
        <p role="status">{{ result.falseStart ? 'False start' : 'Your response · ' + result.elapsedMs + ' ms' }}</p>
      }
      @if (complete()) {
        <ul class="reaction-results" aria-label="Reaction results">
          @for (player of players(); track player.slot) {
            @let result = resultFor(player.slot);
            <li><strong>{{ player.nickname }}</strong>
              <span>{{ result?.falseStart ? 'False start' : result?.elapsedMs != null ? result?.elapsedMs + ' ms' : 'No response' }}</span>
            </li>
          }
        </ul>
      }
      <p class="muted">The clock allows for a short delay in sending the signal. Your connection and device still affect the score.</p>
    </section>
  `,
  styles: `
    .reaction-game { display: grid; gap: .85rem; }
    .reaction-state {
      min-height: 9rem;
      display: grid;
      place-items: center;
      border: 3px solid #d6a244;
      border-radius: .75rem;
      color: #fff0c6;
      background: #2b2434;
      font-size: clamp(1.35rem, 5vw, 2.75rem);
      font-weight: 750;
    }
    .reaction-state.go { border-color: #78d0a3; color: #d8ffdf; background: #174337; }
    .reaction-game .button { min-height: 3.2rem; }
    .reaction-results { display: grid; gap: .55rem; list-style: none; margin: 0; padding: 0; }
    .reaction-results li { display: flex; flex-wrap: wrap; justify-content: space-between; gap: .5rem; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ReactionChallenge {
  readonly round = input.required<ReactionRound>();
  readonly ready = input.required<boolean>();
  readonly canSubmit = input.required<boolean>();
  readonly complete = input.required<boolean>();
  readonly mySlot = input.required<number>();
  readonly players = input.required<{ slot: number; nickname: string }[]>();
  readonly react = output<void>();
  readonly own = computed(() => this.resultFor(this.mySlot()));

  resultFor(slot: number) { return this.round().results.find(result => result.slot === slot); }
}
