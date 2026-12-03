import { DatePipe, DecimalPipe } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, computed, DestroyRef, effect, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, errorMessage, query, SessionStore } from './core';
import { Realtime } from './realtime';
import { Pwa } from './pwa';
import { StrategyBoard, StrategyPosition } from './strategy-board';
import { SudokuBoard, SudokuPosition } from './sudoku-board';
import { TypingChallenge, TypingRound } from './typing-challenge';
import { ReactionChallenge, ReactionRound } from './reaction-challenge';
import { WildCards, WildCardsPosition } from './wild-cards';
import { DrawingGame, DrawingGameView } from './drawing-game';

interface Definition {
  id: string;
  title: string;
  minPlayers: number;
  maxPlayers: number;
  supportsSolo: boolean;
  rules: string;
}
interface Player {
  slot: number;
  nickname: string;
  ready: boolean;
  forfeited: boolean;
  bot: boolean;
}
interface GameState {
  scores: number[];
  board?: (number | null)[];
  cards?: (number | null)[];
  matched?: number[];
  question?: string;
  options?: string[];
  round?: number;
  totalRounds?: number;
  clue?: string;
  wordLength?: number;
  guesses?: { slot: number; text: string; marks: string[] }[];
  answer?: string;
  positions?: number[];
  jumps?: Record<number, number>;
  tokens?: number[][];
  dice?: number;
  legalTokens?: number[];
  turnAction?: 'roll' | 'move';
  lastRoll?: { slot: number; dice: number[]; points: number } | null;
  strategy?: StrategyPosition | null;
  sudoku?: SudokuPosition | null;
  typing?: TypingRound | null;
  reaction?: ReactionRound | null;
  wildCards?: WildCardsPosition | null;
  drawing?: DrawingGameView | null;
}
interface Room {
  id: string;
  code: string;
  rematchRoomId?: string | null;
  gameId: string;
  version: number;
  status: 'lobby' | 'playing' | 'complete' | 'expired';
  players: Player[];
  solo: boolean;
  hostSlot: number;
  mySlot: number;
  turnSlot: number | null;
  deadline: string | null;
  turnSeconds: number;
  graceSeconds: number;
  state: GameState | null;
  winnerSlots: number[];
  resultReason: string | null;
  updatedAt: string;
  serverTime?: string;
}
interface Move { action: string; index?: number; text?: string; moveId: string; version: number }
interface Invitation {
  id: string;
  roomId: string;
  gameId: string;
  fromNickname: string;
  createdAt: string;
  expiresAt: string;
}
interface Totals { played: number; wins: number; losses: number; draws: number }
interface Stats extends Totals { byGame: Partial<Record<string, Totals>> }
interface ShareChat { id: string; title: string; kind: 'direct' | 'group' }

const symbols: Record<string, string> = {
  'tic-tac-toe': '✕', 'connect-four': '◉', 'memory-match': '◇', 'friends-quiz': '?',
  'word-puzzle': 'Aa', 'snakes-and-ladders': '⌁', ludo: '⚄', 'dice-sprint': '⚅', chess: '♞', checkers: '◉',
  sudoku: '⊞', 'typing-challenge': '⌨', 'reaction-challenge': 'ϟ',
};

@Component({
  selector: 'fcm-game-link',
  template: '<p role="status" class="muted">Opening this game room…</p>',
})
export class RoomRedirect {
  constructor() {
    const route = inject(ActivatedRoute);
    const router = inject(Router);
    const mode = inject(SessionStore).current()?.mode === 'demo' ? 'demo' : 'app';
    const code = route.snapshot.paramMap.get('code') ?? '';
    void router.navigate(['/', mode, 'join', code], { replaceUrl: true });
  }
}

@Component({
  selector: 'fcm-games',
  imports: [DatePipe, DecimalPipe, FormsModule, RouterLink, StrategyBoard, SudokuBoard, TypingChallenge, ReactionChallenge, WildCards, DrawingGame],
  templateUrl: './games.html',
  styleUrl: './games.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Games {
  private readonly api = inject(Api);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly session = inject(SessionStore);
  private readonly realtime = inject(Realtime);
  private readonly pwa = inject(Pwa);
  private readonly destroy = inject(DestroyRef);
  private routeVersion = 0;
  private deadlineRefresh = '';
  private offset = 0;
  private lastFetch = 0;
  private reactionWait = '';
  readonly signalRoom = signal('');
  private readonly now = signal(Date.now());
  readonly mode = computed(() => this.session.current()?.mode === 'demo' ? 'demo' : 'app');
  readonly catalogPath = computed(() => this.mode() === 'demo' ? '/demo' : '/app/games');
  readonly page = signal<'catalog' | 'room' | 'join' | 'stats' | 'invitations'>('catalog');
  readonly games = signal<Definition[]>([]);
  readonly rooms = signal<Room[]>([]);
  readonly room = signal<Room | null>(null);
  readonly gamePrice = signal<{ coins: number; version: string } | null>(null);
  readonly stats = signal<Stats | null>(null);
  readonly invites = signal<Invitation[]>([]);
  readonly selection = signal<Definition | null>(null);
  readonly loading = signal(true);
  readonly busy = signal(false);
  readonly error = signal('');
  readonly notice = signal('');
  readonly retry = signal<Move | null>(null);
  readonly chats = signal<ShareChat[] | null>(null);
  readonly shareOpen = signal(false);
  readonly shareAddress = signal('');
  readonly canLoadMore = signal(false);
  readonly connection = this.realtime.state;
  readonly dieFaces = ['⚀', '⚁', '⚂', '⚃', '⚄', '⚅'];
  readonly columns = [0, 1, 2, 3, 4, 5, 6];
  readonly cardFaces = ['✦', '◆', '☾', '☀', '✚', '♣', '◉', '▲'];
  readonly snakeSquares = Array.from({ length: 100 }, (_, index) => {
    const row = 9 - Math.floor(index / 10);
    const column = index % 10;
    return row * 10 + (row % 2 === 0 ? column + 1 : 10 - column);
  });
  readonly ludoTrack = Array.from({ length: 52 }, (_, index) => {
    if (index < 13) return { square: index, row: 1, column: index + 1 };
    if (index < 26) return { square: index, row: index - 12, column: 14 };
    if (index < 39) return { square: index, row: 14, column: 40 - index };
    return { square: index, row: 53 - index, column: 1 };
  });
  readonly ludoSafe = new Set([0, 8, 13, 21, 26, 34, 39, 47]);

  code = '';
  username = '';
  guess = '';
  shareChatId = '';
  createSolo = false;
  turnSeconds = 45;
  lobbyMinutes = 15;
  graceSeconds = 90;
  private chatOperation: { conversation: string; body: string; id: string } | null = null;

  readonly secondsLeft = computed(() => {
    const deadline = this.room()?.deadline;
    return deadline ? Math.max(0, Math.ceil((Date.parse(deadline) - this.now() - this.offset) / 1000)) : null;
  });
  readonly challengeStartsIn = computed(() => {
    const start = this.room()?.state?.typing?.startsAt;
    return start ? Math.max(0, Math.ceil((Date.parse(start) - this.now() - this.offset) / 1000)) : 0;
  });
  readonly myTurn = computed(() => {
    const room = this.room();
    if (!room || room.status !== 'playing') return false;
    const typing = room.state?.typing;
    const reaction = room.state?.reaction;
    const canMove = typing ? !!typing.prompt && !typing.results.some(result => result.slot === room.mySlot)
      : reaction ? !reaction.results.some(result => result.slot === room.mySlot)
      : !!room.state?.drawing || room.turnSlot === room.mySlot;
    return canMove
      && !room.players.find(player => player.slot === room.mySlot)?.forfeited && !this.busy() && !this.retry();
  });
  readonly canStart = computed(() => {
    const room = this.room();
    const game = this.games().find(definition => definition.id === room?.gameId);
    return !!room && !!game && room.hostSlot === room.mySlot && room.players.every(player => player.ready)
      && (room.solo || room.players.length >= game.minPlayers);
  });

  constructor() {
    this.route.paramMap.pipe(takeUntilDestroyed()).subscribe(params => {
      const id = params.get('id');
      const code = params.get('code');
      const page = this.route.snapshot.data['page'] as 'stats' | 'invitations' | undefined;
      this.routeVersion++;
      this.signalRoom.set('');
      this.room.set(null);
      this.retry.set(null);
      this.error.set('');
      this.notice.set('');
      this.busy.set(false);
      this.shareOpen.set(false);
      this.shareAddress.set('');
      if (code) this.code = code;
      this.page.set(id ? 'room' : code ? 'join' : page ?? 'catalog');
      void this.refresh(true);
      if (id) void this.refreshGamePrice();
    });

    const unsubscribe = this.realtime.syncWith(() => this.load());
    const timer = setInterval(() => this.tick(), 1000);
    this.destroy.onDestroy(() => {
      unsubscribe();
      clearInterval(timer);
      this.routeVersion++;
    });
    effect(() => {
      const event = this.realtime.event();
      if (!event) return;
      const room = this.room();
      const data = event.payload as { roomId?: string; version?: number } | null;
      if (event.name === 'GameStateChanged' && room?.id === data?.roomId && (data?.version ?? 0) > (room?.version ?? 0)) {
        void this.refresh();
      }
      const page = this.page();
      if (event.name === 'GameInvitationReceived' && (page === 'invitations' || page === 'catalog'))
        void this.refresh();
    });
  }

  title(gameId: string) {
    return this.games().find(game => game.id === gameId)?.title ?? gameId;
  }

  glyph(gameId: string) { return symbols[gameId] ?? '◆'; }

  playerName(room: Room, slot: number | null) {
    return room.players.find(player => player.slot === slot)?.nickname ?? 'Player';
  }

  typingSpeed(room: Room, slot: number) {
    return room.state?.typing?.results.find(result => result.slot === slot)?.hundredthsWpm;
  }

  select(game: Definition, solo: boolean) {
    this.createSolo = solo;
    this.selection.set(game);
    requestAnimationFrame(() => document.getElementById('game-config-title')?.focus());
    this.error.set('');
  }

  async refresh(showSpinner = false) {
    const version = this.routeVersion;
    if (showSpinner) this.loading.set(true);
    try {
      await this.load();
      if (version === this.routeVersion) this.error.set('');
    } catch (error) {
      if (version === this.routeVersion) this.error.set(errorMessage(error, 'Could not refresh games.'));
    } finally {
      if (showSpinner && version === this.routeVersion) this.loading.set(false);
    }
  }

  private async load() {
    const page = this.page();
    const version = this.routeVersion;
    const gameId = this.route.snapshot.paramMap.get('id');
    const definitions = this.games().length || page === 'join'
      ? Promise.resolve(null)
      : this.api.get<Definition[]>('/games');
    let request: Promise<Room | Room[] | Invitation[] | Stats | null>;
    switch (page) {
      case 'room':
        this.lastFetch = Date.now();
        request = this.api.get<Room>('/rooms/' + gameId);
        break;
      case 'catalog':
        request = this.api.get<Room[]>('/rooms');
        break;
      case 'stats':
        request = this.api.get<Stats>('/games/stats');
        break;
      case 'invitations':
        request = this.api.get<Invitation[]>('/rooms/invitations');
        break;
      default:
        request = Promise.resolve(null);
    }
    const [known, data] = await Promise.all([definitions, request]);
    if (version !== this.routeVersion) return;
    if (known) this.games.set(known);
    switch (page) {
      case 'room':
        this.applyRoom(data as Room);
        break;
      case 'catalog':
        this.rooms.set(data as Room[]);
        this.canLoadMore.set(this.rooms().length === 30);
        break;
      case 'stats':
        this.stats.set(data as Stats);
        break;
      case 'invitations':
        this.invites.set(data as Invitation[]);
        break;
    }
  }

  async moreHistory() {
    const last = this.rooms().at(-1);
    if (!last) return;
    await this.run(async () => {
      const next = await this.api.get<Room[]>('/rooms' + query({ before: last.updatedAt, beforeId: last.id }));
      this.rooms.update(previous => [...previous, ...next.filter(room => previous.every(old => old.id !== room.id))]);
      this.canLoadMore.set(next.length === 30);
    });
  }

  async create() {
    const selected = this.selection();
    if (!selected) return;
    await this.run(async () => {
      const room = await this.api.post<Room>('/rooms', {
        gameId: selected.id, solo: this.createSolo, turnSeconds: this.turnSeconds, lobbyMinutes: this.lobbyMinutes,
        graceSeconds: this.graceSeconds,
      });
      this.selection.set(null);
      await this.open(room.id);
    });
  }

  async join() {
    const code = this.code.trim().toUpperCase();
    if (!/^[A-HJ-NP-Z2-9]{7}$/.test(code)) {
      this.error.set('Enter a seven-character room code.');
      return;
    }
    await this.run(async () => {
      const room = await this.api.post<Room>('/rooms/join', { code });
      await this.open(room.id, this.page() === 'join');
    });
  }

  async ready(ready: boolean) { await this.change('ready', { ready }); }

  async start() {
    const price = this.gamePrice();
    if (!price) {
      await this.refreshGamePrice();
      return;
    }
    await this.change('start' + query({ quoteVersion: price.version }));
    if (this.room()?.status === 'lobby') void this.refreshGamePrice();
  }

  async refreshGamePrice() {
    try {
      this.gamePrice.set(await this.api.get<{ coins: number; version: string }>('/wallet/game-price'));
    } catch {
      this.gamePrice.set(null);
    }
  }

  async leave() {
    await this.run(async () => {
      const id = this.room()?.id;
      if (!id) return;
      await this.api.post('/rooms/' + id + '/leave');
      await this.router.navigateByUrl(this.catalogPath(), { replaceUrl: true });
    });
  }

  async rematch() {
    await this.run(async () => {
      const id = this.room()?.id;
      if (!id) return;
      const room = await this.api.post<Room>('/rooms/' + id + '/rematch');
      await this.open(room.id);
    });
  }

  async play(action: string, index?: number, text?: string) {
    const room = this.room();
    if (!room || !this.myTurn()) return;
    await this.send({ action, index, text, moveId: crypto.randomUUID(), version: room.version });
  }

  async retryMove() {
    const move = this.retry();
    if (move) await this.send(move);
  }

  async sendGuess() {
    const guess = this.guess.trim();
    if (!/^[a-z]{5}$/i.test(guess)) {
      this.error.set('Enter a five-letter word.');
      return;
    }
    await this.play('guess', undefined, guess);
  }

  private async send(move: Move) {
    const room = this.room();
    if (!room || this.busy()) return;
    const version = this.routeVersion;
    this.busy.set(true);
    this.error.set('');
    try {
      const updated = await this.api.post<Room>('/rooms/' + room.id + '/moves', move);
      if (version !== this.routeVersion) return;
      this.applyRoom(updated);
      this.retry.set(null);
      if (move.action === 'guess') this.guess = '';
    } catch (error) {
      if (version !== this.routeVersion) return;
      const status = error instanceof HttpErrorResponse ? error.status : 0;
      if (status === 409) {
        this.retry.set(null);
        await this.refresh();
      } else if (status === 0 || status >= 500) {
        this.retry.set(move);
      } else {
        this.retry.set(null);
      }
      if (version === this.routeVersion) this.error.set(errorMessage(error, 'Could not submit this move.'));
    } finally {
      if (version === this.routeVersion) this.busy.set(false);
    }
  }

  async invite() {
    const room = this.room();
    const username = this.username.trim();
    if (!room || !username) return;
    await this.run(async () => {
      await this.api.post('/rooms/' + room.id + '/invitations', { username });
      this.username = '';
      this.notice.set('Game invitation sent.');
    });
  }

  async respond(invite: Invitation, accept: boolean) {
    await this.run(async () => {
      const room = await this.api.post<Room | null>('/rooms/invitations/' + invite.id + (accept ? '/accept' : '/decline'));
      if (accept && room) await this.open(room.id);
      else this.invites.update(items => items.filter(item => item.id !== invite.id));
    });
  }

  async copyRoomLink(room: Room) {
    const link = new URL('/join/' + room.code, location.origin).href;
    this.shareAddress.set(link);
    try {
      await navigator.clipboard.writeText(link);
      this.notice.set('Room link copied.');
    } catch {
      this.notice.set('Select the room link to copy it.');
    }
  }

  async showChatShare() {
    this.shareOpen.update(show => !show);
    if (!this.shareOpen() || this.chats()) return;
    await this.run(async () => this.chats.set(await this.api.get<ShareChat[]>('/conversations')));
  }

  async shareChat(room: Room) {
    const id = this.shareChatId;
    if (!id) return;
    await this.run(async () => {
      const body = '/join/' + room.code;
      const previous = this.chatOperation;
      if (!previous || previous.conversation !== id || previous.body !== body)
        this.chatOperation = { conversation: id, body, id: crypto.randomUUID() };
      await this.api.post('/conversations/' + id + '/messages', { body, clientOperationId: this.chatOperation!.id });
      this.chatOperation = null;
      this.shareOpen.set(false);
      this.notice.set('Room link shared in chat.');
    });
  }

  async switchCredential() {
    const room = this.room();
    if (!room) return;
    await this.run(async () => {
      const ticket = await this.api.post<{ ticket: string }>('/rooms/' + room.id + '/resume-ticket');
      sessionStorage.setItem('fcm:room-resume', ticket.ticket);
      try {
        if (this.mode() === 'app') await this.pwa.unsubscribe().catch(() => undefined);
        await this.session.logout({ preserveResume: true, to: '/login' });
      } catch (error) {
        sessionStorage.removeItem('fcm:room-resume');
        throw error;
      }
    });
  }

  formatRoomStatus(room: Room) {
    if (room.status === 'lobby') return 'In lobby';
    if (room.status === 'playing') return 'In progress';
    if (room.status === 'expired') return 'Expired';
    if (room.resultReason === 'moderated') return 'Ended by moderation';
    if (!room.winnerSlots.length || room.winnerSlots.length > 1) return 'Draw';
    return room.winnerSlots.includes(room.mySlot) ? 'Won' : 'Complete';
  }

  resultText(room: Room) {
    if (room.status === 'expired') return 'The lobby has closed.';
    if (room.resultReason === 'moderated') return 'A moderator ended the room.';
    if (!room.winnerSlots.length || room.winnerSlots.length > 1) return 'The game ended in a draw.';
    const winner = room.winnerSlots[0];
    if (winner === room.mySlot) return 'You won!';
    return this.playerName(room, winner) + ' won.';
  }

  ludoPlayersAt(room: Room, square: number) {
    return room.players.filter(player => !player.forfeited && room.state?.tokens?.[player.slot]
      ?.some(progress => progress >= 0 && progress <= 50 && (player.slot * 13 + progress) % 52 === square));
  }

  cardUnavailable(state: GameState, index: number) {
    if (state.cards?.[index] == null) return false;
    const remaining = state.cards.filter((card, position) => card !== null && !state.matched?.includes(position));
    return remaining.length === 1;
  }

  tokenPosition(progress: number) {
    if (progress < 0) return 'Base';
    if (progress === 56) return 'Home';
    if (progress > 50) return 'Lane ' + (progress - 50);
    return 'Step ' + (progress + 1);
  }

  private async change(action: string, body: unknown = {}) {
    await this.run(async () => {
      const id = this.room()?.id;
      if (id) this.applyRoom(await this.api.post<Room>('/rooms/' + id + '/' + action, body));
    });
  }

  private async run(work: () => Promise<void>) {
    if (this.busy()) return;
    const version = this.routeVersion;
    this.busy.set(true);
    this.error.set('');
    this.notice.set('');
    try {
      await work();
    } catch (error) {
      if (version === this.routeVersion) this.error.set(errorMessage(error));
    } finally {
      if (version === this.routeVersion) this.busy.set(false);
    }
  }

  private open(id: string, replaceUrl = false) {
    return this.router.navigate(['/', this.mode(), 'games', id], { replaceUrl });
  }

  private applyRoom(room: Room) {
    if (room.id !== this.route.snapshot.paramMap.get('id') || (this.room()?.version ?? 0) > room.version) return;
    if (room.serverTime) this.offset = Date.parse(room.serverTime) - Date.now();
    this.room.set(room);
  }

  private async waitForReaction(room: Room) {
    this.reactionWait = room.id;
    const routeVersion = this.routeVersion;
    try {
      await this.api.post('/rooms/' + room.id + '/reaction-signal', {});
      if (this.routeVersion === routeVersion && this.room()?.id === room.id)
        this.signalRoom.set(room.id);
    } catch {
      // A disconnection can retry on the next visible tick while the round is open.
    } finally {
      if (this.reactionWait === room.id) this.reactionWait = '';
    }
  }

  private tick() {
    const now = Date.now();
    this.now.set(now);
    const room = this.room();
    if (!room?.deadline || this.busy() || !navigator.onLine || document.visibilityState === 'hidden') return;
    if (room.state?.reaction && this.myTurn() && this.secondsLeft() && this.signalRoom() !== room.id && this.reactionWait !== room.id)
      void this.waitForReaction(room);
    const typing = room.state?.typing;
    if (typing && !typing.prompt && this.challengeStartsIn() === 0 && now - this.lastFetch >= 750) {
      void this.refresh();
      return;
    }
    const key = room.id + room.deadline;
    const crossed = now + this.offset > Date.parse(room.deadline) + 750;
    if ((crossed && this.deadlineRefresh !== key) || (this.connection() === 'degraded' && now - this.lastFetch >= 12000)) {
      this.deadlineRefresh = key;
      void this.refresh();
    }
  }
}
