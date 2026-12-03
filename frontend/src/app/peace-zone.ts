import { Component, DestroyRef, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { SessionStore } from './core';

type LocalNotes = { note: string; goal: string; mood: string };
const blankNotes: LocalNotes = { note: '', goal: '', mood: '' };
const phases = ['Breathe in', 'Hold gently', 'Breathe out'];

@Component({
  selector: 'fcm-peace-zone',
  imports: [FormsModule],
  template: `
    <header class="page-head"><h1>Peace Zone</h1><p>Take a breath, start a focus session, or write privately.</p></header>
    <div class="grid-two">
      <section class="card stack" aria-labelledby="peace-breathe">
        <h2 id="peace-breathe">Guided breathing</h2>
        <div class="breath-display">
          <div aria-hidden="true" class="breath-circle" [class.breathing]="breathing()"></div>
          <p role="status">{{breathing() ? breathPhase() : 'Ready when you are'}}</p>
        </div>
        <div class="row">
          <button type="button" class="button button-primary" (click)="toggleBreathing()">{{breathing() ? 'Stop' : 'Start breathing'}}</button>
          <button type="button" class="button" [attr.aria-pressed]="soundOn()" (click)="toggleSound()">{{soundOn() ? 'Mute ambient sound' : 'Play ambient sound'}}</button>
        </div>
        @if (soundProblem()) { <p class="muted" role="status">{{soundProblem()}}</p> }
      </section>
      <section class="card stack" aria-labelledby="peace-timer">
        <h2 id="peace-timer">Focus and break timer</h2>
        <div class="row" role="group" aria-label="Timer preset">
          <button class="button" type="button" [attr.aria-pressed]="minutes() === 25" (click)="resetTimer(25)">Focus · 25 min</button>
          <button class="button" type="button" [attr.aria-pressed]="minutes() === 5" (click)="resetTimer(5)">Break · 5 min</button>
        </div>
        <p class="peace-clock" role="timer" aria-live="off">{{clock()}}</p>
        @if (finished()) { <p class="notice positive" role="status">Timer finished.</p> }
        <div class="row">
          <button type="button" class="button button-primary" (click)="toggleTimer()">{{deadline() ? 'Pause' : finished() ? 'Start again' : 'Start'}}</button>
          <button type="button" class="button" (click)="resetTimer(minutes())">Reset</button>
        </div>
      </section>
      <section class="card form-stack" aria-labelledby="peace-notes">
        <h2 id="peace-notes">Private journal</h2>
        <p class="muted">Your notes stay in this browser and are never sent to FCM. Clearing browser data removes them. Anyone with access to this browser profile may be able to read local data.</p>
        <label>How are you feeling?
          <select [(ngModel)]="notes.mood" aria-label="Mood">
            <option value="">Prefer not to say</option><option>Calm</option><option>Hopeful</option><option>Tired</option><option>Overwhelmed</option>
          </select>
        </label>
        <label>One small goal<input type="text" maxlength="160" [(ngModel)]="notes.goal"></label>
        <label>Journal entry<textarea rows="6" maxlength="8000" [(ngModel)]="notes.note"></textarea></label>
        <div class="row"><button type="button" class="button button-primary" (click)="saveNotes()">Save on this device</button></div>
        @if (notice()) { <p class="muted" role="status">{{notice()}}</p> }
      </section>
      <section class="card stack" aria-labelledby="peace-reflection">
        <h2 id="peace-reflection">A moment to reflect</h2>
        <p>{{prompts[prompt()]}}</p>
        <div><button type="button" class="button" (click)="prompt.update(nextPrompt)">Next reflection</button></div>
      </section>
    </div>
  `,
  styles: `
    .breath-display { display: grid; justify-items: center; gap: 14px; padding-block: 24px; }
    .breath-circle { width: 104px; height: 104px; border-radius: 50%; background: var(--surface); box-shadow: 0 0 0 2px var(--accent); }
    .breathing { animation: breathe 12s ease-in-out infinite; }
    .peace-clock { font-variant-numeric: tabular-nums; font-size: clamp(2.8rem, 10vw, 4.75rem); line-height: 1.15; }
    @keyframes breathe { 0%, 100% { transform: scale(.85); } 33%, 50% { transform: scale(1.2); } }
    @media (prefers-reduced-motion: reduce) { .breathing { animation: none; } }
  `,
})
export class PeaceZone {
  private readonly store = inject(SessionStore);
  private readonly key = 'fcm:peace:' + (this.store.current()?.ownerId ?? '');
  private breathStart = 0;
  private audio?: AudioContext;
  readonly minutes = signal(25);
  readonly remaining = signal(1500);
  readonly deadline = signal<number | null>(null);
  readonly finished = signal(false);
  readonly breathing = signal(false);
  readonly breathPhase = signal(phases[0]);
  readonly soundOn = signal(false);
  readonly soundProblem = signal('');
  readonly notice = signal('');
  readonly prompt = signal(0);
  readonly prompts = [
    'Name one ordinary thing that made today easier.',
    'Notice where you can relax your shoulders or unclench your hands.',
    'Think of someone who helped you recently. What would you like them to know?',
  ];
  readonly nextPrompt = (index: number) => (index + 1) % this.prompts.length;
  readonly clock = computed(() => Math.floor(this.remaining() / 60) + ':' + String(this.remaining() % 60).padStart(2, '0'));
  notes = this.loadNotes();

  constructor() {
    const tick = setInterval(() => this.tick(), 250);
    inject(DestroyRef).onDestroy(() => {
      clearInterval(tick);
      void this.audio?.close().catch(() => undefined);
    });
  }

  private tick() {
    const now = Date.now();
    const end = this.deadline();
    if (end !== null) {
      const seconds = Math.max(0, Math.ceil((end - now) / 1000));
      this.remaining.set(seconds);
      if (seconds === 0) { this.deadline.set(null); this.finished.set(true); }
    }
    if (this.breathing()) {
      const elapsed = (now - this.breathStart) % 12000;
      this.breathPhase.set(phases[elapsed < 4000 ? 0 : elapsed < 6000 ? 1 : 2]);
    }
  }

  toggleBreathing() {
    this.breathStart = Date.now();
    this.breathPhase.set(phases[0]);
    this.breathing.update(value => !value);
  }

  toggleTimer() {
    if (this.deadline()) {
      this.tick();
      this.deadline.set(null);
      return;
    }
    if (this.finished()) this.resetTimer(this.minutes());
    this.deadline.set(Date.now() + this.remaining() * 1000);
  }

  resetTimer(minutes: number) {
    this.deadline.set(null);
    this.minutes.set(minutes);
    this.remaining.set(minutes * 60);
    this.finished.set(false);
  }

  async toggleSound() {
    this.soundProblem.set('');
    if (this.audio) {
      await this.audio.close().catch(() => undefined);
      this.audio = undefined;
      this.soundOn.set(false);
      return;
    }
    try {
      this.audio = new AudioContext();
      const { sampleRate } = this.audio;
      const buffer = this.audio.createBuffer(1, sampleRate * 3, sampleRate);
      const data = buffer.getChannelData(0);
      for (let index = 0; index < data.length; index++) data[index] = Math.random() * 2 - 1;
      const source = this.audio.createBufferSource();
      const filter = this.audio.createBiquadFilter();
      const gain = this.audio.createGain();
      filter.type = 'lowpass';
      filter.frequency.value = 350;
      gain.gain.value = .15;
      source.buffer = buffer;
      source.loop = true;
      source.connect(filter).connect(gain).connect(this.audio.destination);
      source.start();
      await this.audio.resume();
      this.soundOn.set(true);
    } catch {
      await this.audio?.close().catch(() => undefined);
      this.audio = undefined;
      this.soundProblem.set('Ambient sound is unavailable in this browser.');
    }
  }

  private loadNotes(): LocalNotes {
    try {
      const entry = JSON.parse(localStorage.getItem(this.key) ?? 'null') as Partial<LocalNotes> | null;
      return { ...blankNotes, ...entry };
    } catch { return { ...blankNotes }; }
  }

  saveNotes() {
    try {
      localStorage.setItem(this.key, JSON.stringify(this.notes));
      this.notice.set('Saved in this browser.');
    } catch { this.notice.set('This browser could not save the entry.'); }
  }
}
