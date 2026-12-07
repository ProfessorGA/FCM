import { ChangeDetectionStrategy, Component, computed, input, output, signal } from '@angular/core';
import type { GameBoardAction } from './strategy-board';

interface WildCard { id: number; suit: string | null; face: string }
interface WildLane { top: WildCard; suit: string }
interface WildOption { cardId: number; lane: number }
export interface WildCardsPosition {
  round: number;
  lanes: WildLane[];
  hand: WildCard[];
  options: WildOption[];
  handSizes: number[];
  drawCount: number;
  echoLane: number | null;
  lastWinner: number | null;
  lastAward: number;
  target: number;
}

const labels: Record<string, string> = { coral: 'Coral', mint: 'Mint', ink: 'Ink', gold: 'Gold', prism: 'Prism' };
const faces: Record<string, string> = { bridge: 'Bridge', echo: 'Echo', prism: 'Prism' };
const symbols: Record<string, string> = { coral: '△', mint: '✧', ink: '□', gold: '○', prism: '◆' };

@Component({
  selector: 'fcm-wild-cards',
  templateUrl: './wild-cards.html',
  styleUrl: './wild-cards.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class WildCards {
  readonly round = input.required<WildCardsPosition>();
  readonly canPlay = input.required<boolean>();
  readonly complete = input.required<boolean>();
  readonly turnSlot = input<number | null>(null);
  readonly players = input.required<{ slot: number; nickname: string; forfeited: boolean }[]>();
  readonly score = input.required<number[]>();
  readonly commitMove = output<GameBoardAction>();
  readonly suits = ['coral', 'mint', 'ink', 'gold'];
  readonly laneNames = ['Day lane', 'Night lane'];
  private readonly chosenId = signal<number | null>(null);
  readonly prismLane = signal<number | null>(null);
  readonly chosen = computed(() => this.round().hand.find(card => card.id === this.chosenId()));
  readonly options = computed(() => this.canPlay() ? this.round().options : []);
  readonly usable = computed(() => new Set(this.options().map(option => option.cardId)));
  readonly availableLanes = computed(() =>
    new Set(this.options().filter(option => option.cardId === this.chosen()?.id).map(option => option.lane))
  );
  readonly instruction = computed(() => {
    if (this.complete()) return 'Match complete';
    if (!this.canPlay()) return 'Waiting for the current turn';
    if (this.prismLane() !== null) return 'Choose the new suit';
    if (this.chosen()) return 'Choose a lit lane for ' + this.cardName(this.chosen()!);
    if (this.round().echoLane !== null) return 'Play in the Echo lane or pass';
    return this.usable().size ? 'Pick a card, then choose a lane' : 'Draw a card to end your turn';
  });

  choose(card: WildCard) {
    if (!this.usable().has(card.id)) return;
    this.chosenId.set(this.chosenId() === card.id ? null : card.id);
    this.prismLane.set(null);
  }

  chooseLane(lane: number) {
    if (!this.availableLanes().has(lane)) return;
    if (this.chosen()?.face === 'prism')
      this.prismLane.set(lane);
    else
      this.play(lane);
  }

  suit(suit: string) {
    const lane = this.prismLane();
    if (lane !== null && this.chosen()?.face === 'prism') this.play(lane, suit);
  }

  drawOrPass() {
    if (!this.canPlay() || this.complete()) return;
    this.reset();
    this.commitMove.emit({ action: this.round().echoLane == null ? 'pull-card' : 'pass-echo' });
  }

  label(suit: string | null) { return labels[suit ?? 'prism']; }
  face(card: WildCard) { return faces[card.face] ?? card.face; }
  mark(suit: string | null) { return symbols[suit ?? 'prism']; }
  playerName(slot: number) { return this.players().find(player => player.slot === slot)?.nickname; }
  cardName(card: WildCard) { return card.suit ? this.label(card.suit) + ' ' + this.face(card) : this.face(card); }

  private play(lane: number, suit?: string) {
    const card = this.chosen();
    if (!card || !this.availableLanes().has(lane)) return;
    this.reset();
    this.commitMove.emit({ action: 'play-card', index: card.id * 2 + lane, text: suit });
  }

  private reset() {
    this.chosenId.set(null);
    this.prismLane.set(null);
  }
}
