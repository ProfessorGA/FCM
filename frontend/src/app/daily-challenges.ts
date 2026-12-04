import { DatePipe, DecimalPipe } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { Api, errorMessage } from './core';

interface DailyChallenge {
  id: string; category: string; question: string; choices: string[]; day: string;
  solved: boolean; attemptsLeft: number; triedChoices: number[];
  rewardCoins: number; rewardXp: number; experience: number; nextDayAt: string;
}
interface AttemptReceipt { day: string; challengeId: string; number: number; correct: boolean; coins: number; experience: number }
interface ChallengeProgress {
  participating: boolean;
  period: 'week' | 'month';
  windowStart: string;
  achievements: { label: string; target: number; earnedOn: string | null }[];
  rankings: { accountId: string; username: string; displayName: string; experience: number }[];
}

@Component({
  selector: 'fcm-daily-challenges',
  imports: [DatePipe, DecimalPipe, FormsModule, RouterLink],
  templateUrl: './daily-challenges.html',
  styleUrl: './wallet.css',
})
export class DailyChallengesPage {
  private readonly api = inject(Api);
  readonly challenge = signal<DailyChallenge | null>(null);
  readonly busy = signal(false);
  readonly error = signal('');
  readonly receipt = signal<AttemptReceipt | null>(null);
  readonly progress = signal<ChallengeProgress | null>(null);
  choice: number | null = null;
  private request: { key: string; id: string } | null = null;

  constructor() { void this.refresh(); }

  refresh() { return this.run(async () => {
    await this.load();
    await this.loadProgress(this.progress()?.period ?? 'week');
  }); }

  changePeriod(period: ChallengeProgress['period']) { return this.run(() => this.loadProgress(period)); }

  toggleLeaderboard(participating: boolean) {
    return this.run(async () => {
      await this.api.put('/wallet/challenges/leaderboard', { participating });
      const current = this.progress();
      if (current) this.progress.set({ ...current, participating, rankings: [] });
      await this.loadProgress(current?.period ?? 'week');
    });
  }

  async answer() {
    const challenge = this.challenge();
    const choice = this.choice;
    if (this.busy() || !challenge || challenge.solved || !challenge.attemptsLeft ||
        choice === null || challenge.triedChoices.includes(choice)) return;
    await this.run(async () => {
      const key = challenge.day + '/' + challenge.id + '/' + choice;
      if (this.request?.key !== key) this.request = { key, id: crypto.randomUUID() };
      try {
        this.receipt.set(await this.api.post<AttemptReceipt>('/wallet/challenges/attempts', {
          day: challenge.day, challengeId: challenge.id, choice, operationId: this.request.id,
        }));
      } catch (error) {
        if (error instanceof HttpErrorResponse && error.status === 409) await this.load();
        throw error;
      }
      this.choice = null;
      this.request = null;
      await this.load();
      if (this.receipt()?.correct) await this.loadProgress(this.progress()?.period ?? 'week');
    });
  }

  private async load() {
    const before = this.challenge();
    const today = await this.api.get<DailyChallenge>('/wallet/challenges/today');
    if (before?.day !== today.day || before?.id !== today.id) {
      this.choice = null;
      this.receipt.set(null);
    }
    this.challenge.set(today);
  }

  private async loadProgress(period: ChallengeProgress['period']) {
    this.progress.set(await this.api.get<ChallengeProgress>('/wallet/challenges/progress?period=' + period));
  }

  private async run(work: () => Promise<void>) {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    try { await work(); }
    catch (error) { this.error.set(errorMessage(error)); }
    finally { this.busy.set(false); }
  }
}
