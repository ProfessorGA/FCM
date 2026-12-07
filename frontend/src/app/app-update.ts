import { DOCUMENT } from '@angular/common';
import { DestroyRef, inject, Injectable, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { SwUpdate } from '@angular/service-worker';

const checkInterval = 45_000;
const appAssetCache = /^ngsw:\/:[^:]+:assets:.+:cache$/;

@Injectable({ providedIn: 'root' })
export class AppUpdate {
  private readonly document = inject(DOCUMENT);
  private readonly window = this.document.defaultView!;
  private readonly worker = inject(SwUpdate, { optional: true });
  private readonly runningVersion = this.document.querySelector<HTMLMetaElement>('meta[name="fcm-build"]')?.content;
  private check?: Promise<string | null>;
  readonly available = signal<string | null>(null);
  readonly needsRepair = signal(false);
  readonly dialogOpen = signal(false);
  readonly busy = signal(false);
  readonly problem = signal('');

  constructor() {
    if (this.worker?.isEnabled) {
      this.worker.versionUpdates.pipe(takeUntilDestroyed()).subscribe(event => {
        if (event.type !== 'VERSION_READY') return;
        void this.checkRelease().then(version => {
          if (!version && !this.available()) this.offer(event.latestVersion.hash);
        });
      });
      this.worker.unrecoverable.pipe(takeUntilDestroyed()).subscribe(() => {
        this.needsRepair.set(true);
        this.open();
      });
    }

    if (this.runningVersion) {
      const check = () => {
        if (this.document.visibilityState === 'visible' && this.window.navigator.onLine) void this.checkRelease();
      };
      const timer = this.window.setInterval(check, checkInterval);
      this.document.addEventListener('visibilitychange', check);
      this.window.addEventListener('online', check);
      this.window.addEventListener('focus', check);
      inject(DestroyRef).onDestroy(() => {
        this.window.clearInterval(timer);
        this.document.removeEventListener('visibilitychange', check);
        this.window.removeEventListener('online', check);
        this.window.removeEventListener('focus', check);
      });
      check();
    }
  }

  open() {
    if (this.busy()) return;
    this.problem.set('');
    this.dialogOpen.set(true);
  }

  dismiss() {
    if (!this.busy()) this.dialogOpen.set(false);
  }

  async refresh(hard: boolean) {
    if (this.busy()) return;
    this.problem.set('');
    this.busy.set(true);
    try {
      if (!this.window.navigator.onLine || (this.runningVersion && !await this.checkRelease())) {
        this.problem.set('Connect to the internet and try refreshing again.');
        return;
      }
      if (hard) {
        await this.clearAppAssetCache();
        this.reloadFromNetwork();
      } else if (await this.prepareWorker()) {
        this.window.location.reload();
      } else {
        this.reloadFromNetwork();
      }
    } catch {
      this.problem.set('FCM could not refresh. Please try again.');
    } finally {
      this.busy.set(false);
    }
  }

  private checkRelease(): Promise<string | null> {
    if (!this.runningVersion) return Promise.resolve(null);
    this.check ??= this.readRelease().then(version => {
      if (version && version !== this.runningVersion) this.offer(version);
      return version;
    }).finally(() => { this.check = undefined; });
    return this.check;
  }

  private async readRelease(): Promise<string | null> {
    const url = new URL('fcm-release.json', this.document.baseURI);
    url.searchParams.set('ngsw-bypass', 'true');
    const controller = new AbortController();
    const timer = this.window.setTimeout(() => controller.abort(), 5000);
    try {
      const response = await this.window.fetch(url, { cache: 'no-store', signal: controller.signal });
      if (!response.ok) return null;
      const { version } = await response.json();
      return typeof version === 'string' && /^[a-z0-9-]{8,80}$/i.test(version) ? version : null;
    } catch {
      return null;
    } finally {
      this.window.clearTimeout(timer);
    }
  }

  private offer(version: string) {
    if (this.available() === version) return;
    this.available.set(version);
    // A parallel version check during refresh must not interrupt the reload.
    if (!this.busy()) this.open();
  }

  private async prepareWorker(): Promise<boolean> {
    const worker = this.worker;
    if (!worker?.isEnabled || !this.window.navigator.serviceWorker?.controller) return false;
    let timer: number | undefined;
    try {
      return await Promise.race([
        worker.checkForUpdate().then(() => true, () => false),
        new Promise<boolean>(resolve => { timer = this.window.setTimeout(() => resolve(false), 7500); }),
      ]);
    } finally {
      this.window.clearTimeout(timer);
    }
  }

  private async clearAppAssetCache() {
    if (!('caches' in this.window)) return;
    const caches = this.window.caches;
    const names = await caches.keys();
    await Promise.all(names.filter(name => appAssetCache.test(name)).map(name => caches.delete(name)));
  }

  private reloadFromNetwork() {
    const url = new URL(this.window.location.href);
    url.searchParams.set('ngsw-bypass', 'true');
    url.searchParams.set('fcm-refresh', Date.now().toString());
    this.window.location.replace(url);
  }
}
