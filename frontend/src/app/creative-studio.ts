import { AfterViewInit, Component, ElementRef, inject, signal, viewChild } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { SessionStore } from './core';
import { SharedStudio } from './shared-studio';
import { StudioShare } from './studio-share';

type DesignKind = 'Drawing' | 'Sticker' | 'Avatar' | 'Greeting card' | 'Meme';
interface SavedDesign { id: string; name: string; image: string }
const stockColors = ['#272340', '#53d1be', '#e9bc65', '#f08b9a', '#a68cec', '#ebefec'];

@Component({
  selector: 'fcm-creative-studio',
  imports: [FormsModule, SharedStudio, StudioShare],
  template: `
    <header class="page-head"><h1>Creative Studio</h1><p>Draw or design something, then save a copy on this device.</p></header>
    <div class="grid-two studio-layout">
      <section class="card stack">
        <h2>Canvas</h2>
        <canvas #surface width="680" height="510" aria-label="Drawing canvas" (pointerdown)="begin($event)"
          (pointermove)="draw($event)" (pointerup)="finish()" (pointercancel)="finish()" (lostpointercapture)="finish()"></canvas>
        <div class="row"><button type="button" class="button button-primary" (click)="download()">Download PNG</button>
          <fcm-studio-share [source]="surface" [title]="name" />
          <button type="button" class="button" (click)="save()">Save to scrapbook</button>
          <button type="button" class="button button-quiet" (click)="reset()">Reset canvas</button>
        </div>
        @if (feedback()) { <p class="muted" role="status">{{feedback()}}</p> }
      </section>
      <section class="card form-stack">
        <h2>Design tools</h2>
        <label>Design
          <select [(ngModel)]="kind" (ngModelChange)="reset()">
            @for (choice of kinds; track choice) { <option [value]="choice">{{choice}}</option> }
          </select>
        </label>
        <label>Scrapbook title<input maxlength="70" [(ngModel)]="name" placeholder="Untitled"></label>
        <div class="row studio-colors" role="group" aria-label="Drawing color">
          @for (ink of colors; track ink) {
            <button class="color" [style.background]="ink" [attr.aria-label]="'Color ' + ink" [attr.aria-pressed]="ink === color"
              type="button" (click)="color = ink"></button>
          }
        </div>
        <label>Brush width<input type="range" min="2" max="48" [(ngModel)]="width"></label>
        <label>Caption<input maxlength="48" [(ngModel)]="caption"></label>
        <div><button type="button" class="button" [disabled]="!caption.trim()" (click)="addCaption()">Add caption</button></div>
      </section>
    </div>
    <section class="card stack studio-scrapbook">
      <div><h2>Scrapbook</h2><p class="muted">Saved designs are stored in this browser. Download a copy to keep it elsewhere.</p></div>
      @if (scrapbook().length) {
        <ul class="studio-saved">
          @for (design of scrapbook(); track design.id) {
            <li><button type="button" class="button studio-thumb" (click)="open(design)">
              <img [src]="design.image" alt="" width="104" height="78"><span>{{design.name}}</span>
            </button></li>
          }
        </ul>
      } @else { <p class="muted">Save a design to add it here.</p> }
    </section>
    <fcm-shared-studio/>
  `,
  styles: `
    canvas { width: 100%; height: auto; border-radius: 12px; touch-action: none; }
    .studio-layout { align-items: start; }
    .studio-colors { gap: 10px; }
    .color { width: 34px; height: 34px; border: 1px solid var(--border); border-radius: 50%; }
    .color[aria-pressed=true] { outline: 2px solid var(--accent); outline-offset: 3px; }
    .studio-scrapbook { margin-top: 16px; }
    .studio-saved { display: flex; flex-wrap: wrap; gap: 12px; padding: 0; margin: 0; list-style: none; }
    .studio-thumb { flex-direction: column; height: auto; max-width: 160px; white-space: normal; }
    .studio-thumb img { object-fit: contain; border-radius: 8px; }
  `,
})
export class CreativeStudio implements AfterViewInit {
  private readonly session = inject(SessionStore);
  private readonly localKey = 'fcm:studio:' + (this.session.current()?.ownerId ?? '');
  private readonly surface = viewChild.required<ElementRef<HTMLCanvasElement>>('surface');
  private origin: { x: number; y: number } | null = null;
  readonly colors = stockColors;
  readonly kinds: DesignKind[] = ['Drawing', 'Sticker', 'Avatar', 'Greeting card', 'Meme'];
  readonly scrapbook = signal(this.readScrapbook());
  readonly feedback = signal('');
  kind: DesignKind = 'Drawing';
  name = '';
  caption = '';
  color = stockColors[0];
  width = 8;

  ngAfterViewInit() { this.reset(); }

  reset() {
    const ctx = this.surface().nativeElement.getContext('2d');
    if (!ctx) return;
    const { width, height } = ctx.canvas;
    ctx.clearRect(0, 0, width, height);
    if (this.kind === 'Sticker') return;
    ctx.fillStyle = '#ebefec';
    ctx.fillRect(0, 0, width, height);
    if (this.kind === 'Avatar') {
      ctx.fillStyle = '#a68cec';
      ctx.beginPath(); ctx.ellipse(width / 2, height / 2, 190, 190, 0, 0, Math.PI * 2); ctx.fill();
    } else if (this.kind === 'Greeting card' || this.kind === 'Meme') {
      ctx.fillStyle = this.kind === 'Greeting card' ? '#53d1be' : '#272340';
      ctx.fillRect(18, 18, width - 36, this.kind === 'Greeting card' ? height - 36 : 90);
    }
    this.feedback.set('');
  }

  begin(event: PointerEvent) {
    if (event.button !== 0) return;
    this.surface().nativeElement.setPointerCapture(event.pointerId);
    this.origin = this.point(event);
    this.draw(event);
  }

  draw(event: PointerEvent) {
    const from = this.origin;
    const ctx = this.surface().nativeElement.getContext('2d');
    if (!from || !ctx) return;
    const to = this.point(event);
    ctx.lineCap = 'round'; ctx.lineJoin = 'round'; ctx.lineWidth = this.width; ctx.strokeStyle = this.color;
    ctx.beginPath(); ctx.moveTo(from.x, from.y); ctx.lineTo(to.x + .01, to.y); ctx.stroke();
    this.origin = to;
  }

  finish() { this.origin = null; }

  addCaption() {
    const ctx = this.surface().nativeElement.getContext('2d');
    if (!ctx || !this.caption.trim()) return;
    ctx.fillStyle = this.color;
    ctx.font = 'bold 36px system-ui, sans-serif';
    ctx.textAlign = 'center';
    ctx.fillText(this.caption.trim(), ctx.canvas.width / 2, this.kind === 'Meme' ? 75 : ctx.canvas.height - 65, ctx.canvas.width - 64);
    this.caption = '';
  }

  download() {
    const link = document.createElement('a');
    link.download = 'fcm-design.png';
    link.href = this.surface().nativeElement.toDataURL('image/png');
    link.click();
  }

  save() {
    const next = [{ id: crypto.randomUUID(), name: this.name.trim() || 'Untitled',
      image: this.surface().nativeElement.toDataURL('image/png') }, ...this.scrapbook()].slice(0, 8);
    try {
      localStorage.setItem(this.localKey, JSON.stringify(next));
      this.scrapbook.set(next);
      this.feedback.set('Design saved.');
    } catch { this.feedback.set('Storage is full or unavailable. Download your design to keep a copy.'); }
  }

  open(design: SavedDesign) {
    const ctx = this.surface().nativeElement.getContext('2d');
    if (!ctx) return;
    const image = new Image();
    image.onload = () => {
      ctx.clearRect(0, 0, ctx.canvas.width, ctx.canvas.height);
      ctx.drawImage(image, 0, 0);
      this.name = design.name;
      this.feedback.set('');
    };
    image.src = design.image;
  }

  private point(event: PointerEvent) {
    const canvas = this.surface().nativeElement;
    const rect = canvas.getBoundingClientRect();
    return { x: (event.clientX - rect.left) * canvas.width / rect.width,
      y: (event.clientY - rect.top) * canvas.height / rect.height };
  }

  private readScrapbook(): SavedDesign[] {
    try {
      const raw: unknown = JSON.parse(localStorage.getItem(this.localKey) ?? '[]');
      return Array.isArray(raw) ? raw.filter((item: SavedDesign) => typeof item?.name === 'string' &&
        item.image?.startsWith('data:image/png;base64,')).slice(0, 8) : [];
    } catch { return []; }
  }
}
