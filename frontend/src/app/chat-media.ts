import { Component, DestroyRef, effect, ElementRef, inject, input, output, signal, untracked, viewChild } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { errorMessage } from './core';
import { maximumPhotoInput, preparePhoto } from './prepare-photo';
import { AttachmentLease, attachmentPriceChanged, ChatAttachments, MediaKind, mediaLimits } from './chat-attachments';

interface Draft { kind: MediaKind; data: Blob; url: string; id: string; version: string; coins: number }

@Component({
  selector: 'fcm-chat-media',
  imports: [FormsModule],
  templateUrl: './chat-media.html',
  styleUrl: './chat-media.css',
})
export class ChatMedia {
  private readonly attachments = inject(ChatAttachments);
  readonly conversation = input.required<string>();
  readonly sent = output<void>();
  readonly capabilities = signal<{ enabled: boolean; retentionHours: number } | null>(null);
  readonly draft = signal<Draft | null>(null);
  readonly busy = signal(false);
  readonly problem = signal('');
  readonly recording = signal<Exclude<MediaKind, 'photo'> | null>(null);
  readonly elapsed = signal(0);
  readonly paused = signal(false);
  readonly waveform = signal<number[]>([]);
  readonly camera = viewChild<ElementRef<HTMLVideoElement>>('cameraPreview');
  private readonly picker = viewChild<ElementRef<HTMLDialogElement>>('picker');
  readonly canRecord = typeof MediaRecorder !== 'undefined' && !!navigator.mediaDevices?.getUserMedia;
  caption = '';
  facing: 'user' | 'environment' = 'user';
  private reservation?: AttachmentLease & { caption: string };
  private stream?: MediaStream;
  private recorder?: MediaRecorder;
  private audioContext?: AudioContext;
  private analyser?: AnalyserNode;
  private samples?: Uint8Array<ArrayBuffer>;
  private clock?: ReturnType<typeof setInterval>;
  private generation = 0;

  constructor() {
    void this.attachments.capabilities()
      .then(features => this.capabilities.set(features), () => undefined);
    effect(() => {
      const camera = this.camera();
      this.recording();
      if (camera && this.stream) camera.nativeElement.srcObject = this.stream;
    });
    effect(() => {
      this.conversation();
      untracked(() => this.closeActivePicker());
    });
    const viewport = window.visualViewport;
    viewport?.addEventListener('resize', this.positionPicker);
    viewport?.addEventListener('scroll', this.positionPicker);
    window.addEventListener('resize', this.positionPicker);
    inject(DestroyRef).onDestroy(() => {
      viewport?.removeEventListener('resize', this.positionPicker);
      viewport?.removeEventListener('scroll', this.positionPicker);
      window.removeEventListener('resize', this.positionPicker);
      this.reset();
    });
  }

  openPicker() {
    const picker = this.picker()?.nativeElement;
    if (!picker || picker.open) return;
    picker.showModal();
    this.positionPicker();
  }

  closePicker() {
    if (!this.busy()) this.closeActivePicker();
  }

  cancelPicker(event: Event) {
    event.preventDefault();
    this.closePicker();
  }

  private closeActivePicker() {
    this.picker()?.nativeElement.close();
    this.reset();
  }

  private readonly positionPicker = () => {
    const picker = this.picker()?.nativeElement;
    if (!picker?.open) return;
    const viewport = window.visualViewport;
    const visibleHeight = viewport?.height ?? window.innerHeight;
    const obscured = Math.max(0, window.innerHeight - visibleHeight - (viewport?.offsetTop ?? 0));
    picker.style.setProperty('--attachment-visible-height', visibleHeight + 'px');
    picker.style.setProperty('--attachment-bottom-offset', obscured + 'px');
  };

  async photo(input: HTMLInputElement) {
    const file = input.files?.[0];
    input.value = '';
    if (!file || this.busy() || file.size > maximumPhotoInput) {
      if (file) this.problem.set('Choose a photo of at most 20 MB to prepare.');
      return;
    }
    const generation = this.generation;
    this.busy.set(true);
    this.problem.set('');
    try {
      const data = await preparePhoto(file);
      await this.preview('photo', data, generation);
    } catch (error) {
      if (generation === this.generation)
        this.problem.set(errorMessage(error, 'This photo could not be prepared.'));
    } finally { if (generation === this.generation) this.busy.set(false); }
  }

  async mediaFile(input: HTMLInputElement, kind: 'audio' | 'video') {
    const file = input.files?.[0];
    input.value = '';
    if (!file || this.busy()) return;
    if (!file.size || file.size > mediaLimits[kind]) {
      this.problem.set('Choose a file up to ' + mediaLimits[kind] / 1_000_000 + ' MB.');
      return;
    }
    const generation = this.generation;
    this.busy.set(true);
    this.problem.set('');
    try { await this.preview(kind, file, generation); }
    catch (error) {
      if (generation === this.generation) this.problem.set(errorMessage(error, 'The file could not be prepared.'));
    } finally { if (generation === this.generation) this.busy.set(false); }
  }

  async start(kind: 'audio' | 'video') {
    if (!this.canRecord || this.busy() || this.recording()) return;
    const generation = this.generation;
    const candidates = kind === 'audio' ? ['audio/webm;codecs=opus', 'audio/mp4;codecs=mp4a.40.2', 'audio/mp4']
      : ['video/webm;codecs=vp8,opus', 'video/mp4;codecs=avc1.42E01E,mp4a.40.2', 'video/mp4'];
    const mimeType = candidates.find(type => MediaRecorder.isTypeSupported(type));
    if (!mimeType) { this.problem.set('This browser does not support the available recording formats.'); return; }
    this.busy.set(true);
    this.problem.set('');
    try {
      const stream = await navigator.mediaDevices.getUserMedia({
        audio: true,
        video: kind === 'video' ? { width: { ideal: 640, max: 1280 }, height: { ideal: 480, max: 1280 },
          frameRate: { ideal: 24, max: 30 }, facingMode: { ideal: this.facing } } : false,
      });
      if (generation !== this.generation) { stream.getTracks().forEach(track => track.stop()); return; }
      this.stream = stream;
      this.measureAudio(stream);
      const recorder = this.recorder = new MediaRecorder(stream, { mimeType, audioBitsPerSecond: 64_000, videoBitsPerSecond: 900_000 });
      const parts: Blob[] = [];
      let total = 0;
      let exceeded = false;
      recorder.ondataavailable = event => {
        total += event.data.size;
        if (total > mediaLimits[kind]) { exceeded = true; this.stop(); }
        else if (!exceeded && event.data.size) parts.push(event.data);
      };
      recorder.onerror = () => { exceeded = true; this.stop(); };
      recorder.onstop = () => {
        if (generation !== this.generation) return;
        this.endStream();
        this.busy.set(true);
        if (exceeded) this.problem.set('This recording reached its size limit or was interrupted. Record a shorter clip.');
        const data = new Blob(parts, { type: recorder.mimeType || mimeType });
        void (exceeded || !data.size ? Promise.resolve() : this.preview(kind, data, generation))
          .catch(error => this.problem.set(errorMessage(error, 'The recording preview could not be prepared.')))
          .finally(() => { if (generation === this.generation) this.busy.set(false); });
      };
      recorder.start(300);
      this.recording.set(kind);
      this.elapsed.set(0);
      this.paused.set(false);
      this.waveform.set([]);
      let last = performance.now();
      let activeTime = 0;
      this.clock = setInterval(() => {
        const time = performance.now();
        if (!this.paused()) {
          activeTime += time - last;
          this.updateWaveform();
        }
        last = time;
        const seconds = Math.floor(activeTime / 1000);
        this.elapsed.set(seconds);
        if (seconds >= (kind === 'audio' ? 118 : 58)) this.stop();
      }, 250);
    } catch {
      this.endStream();
      if (generation === this.generation)
        this.problem.set('The camera or microphone could not start. Check your browser permissions.');
    } finally { if (generation === this.generation) this.busy.set(false); }
  }

  stop() { if (this.recorder && this.recorder.state !== 'inactive') this.recorder.stop(); }

  togglePause() {
    if (this.recorder?.state === 'recording') { this.recorder.pause(); this.paused.set(true); }
    else if (this.recorder?.state === 'paused') { this.recorder.resume(); this.paused.set(false); }
  }

  private measureAudio(stream: MediaStream) {
    if (!window.AudioContext) return;
    try {
      const context = this.audioContext = new AudioContext();
      const analyser = this.analyser = context.createAnalyser();
      analyser.fftSize = 256;
      this.samples = new Uint8Array(analyser.fftSize);
      context.createMediaStreamSource(stream).connect(analyser);
      void context.resume().catch(() => undefined);
    } catch { this.analyser = undefined; }
  }

  private updateWaveform() {
    if (!this.analyser || !this.samples) return;
    this.analyser.getByteTimeDomainData(this.samples);
    const peak = this.samples.reduce((max, sample) => Math.max(max, Math.abs(sample - 128)), 0);
    this.waveform.update(previous => [...previous.slice(-19), Math.max(3, Math.round(peak / 1.28))]);
  }

  private async preview(kind: MediaKind, data: Blob, generation: number) {
    const quote = await this.attachments.quote(kind);
    if (generation !== this.generation) return;
    this.releasePreview();
    this.draft.set({ kind, data, url: URL.createObjectURL(data), id: crypto.randomUUID(), ...quote });
  }

  async send() {
    let draft = this.draft();
    if (!draft || this.busy()) return;
    const generation = this.generation;
    const caption = this.caption.trim();
    const conversation = this.conversation();
    this.busy.set(true);
    this.problem.set('');
    try {
      if (this.reservation && caption !== this.reservation.caption) {
        this.cancelUpload();
        draft = { ...draft, id: crypto.randomUUID() };
        this.draft.set(draft);
      }
      const upload = await this.attachments.reserve(conversation, {
        kind: draft.kind, bytes: draft.data.size, caption, operationId: draft.id, quoteVersion: draft.version,
      });
      if (generation !== this.generation) { this.attachments.cancel(upload); return; }
      this.reservation = { ...upload, caption };
      await this.attachments.commit(upload, draft.data);
      if (generation !== this.generation) return;
      this.reservation = undefined;
      this.closeActivePicker();
      this.sent.emit();
    } catch (error) {
      if (generation !== this.generation) return;
      if (attachmentPriceChanged(error)) {
        this.cancelUpload();
        await this.preview(draft.kind, draft.data, generation).catch(() => undefined);
      }
      this.problem.set(errorMessage(error, 'The attachment could not be sent.'));
    } finally { if (generation === this.generation) this.busy.set(false); }
  }

  reset() {
    this.generation++;
    this.stop();
    this.endStream();
    this.cancelUpload();
    this.releasePreview();
    this.busy.set(false);
    this.problem.set('');
    this.caption = '';
  }

  private releasePreview() {
    const current = this.draft();
    if (current) URL.revokeObjectURL(current.url);
    this.draft.set(null);
  }

  private cancelUpload() {
    const reservation = this.reservation;
    this.reservation = undefined;
    if (reservation) this.attachments.cancel(reservation);
  }

  private endStream() {
    if (this.clock) clearInterval(this.clock);
    this.clock = undefined;
    this.stream?.getTracks().forEach(track => track.stop());
    this.stream = undefined;
    this.recorder = undefined;
    if (this.audioContext) void this.audioContext.close().catch(() => undefined);
    this.audioContext = undefined;
    this.analyser = undefined;
    this.samples = undefined;
    this.recording.set(null);
  }
}
