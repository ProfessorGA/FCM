import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { computed, DestroyRef, inject, Injectable, InjectionToken, signal } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { firstValueFrom, timeout } from 'rxjs';
import { isInstalledApp } from './installed-app';

export interface RuntimeConfig {
  apiOrigin: string;
  hubOrigin: string;
}

export const RUNTIME_CONFIG = new InjectionToken<RuntimeConfig>('FCM runtime configuration');

export type Mode = 'main' | 'demo' | 'admin' | 'super' | 'limited';
export type ConnectionState =
  'connecting' | 'connected' | 'degraded' | 'reconnecting' | 'syncing' | 'offline' | 'expired';

export interface Session {
  id: string;
  sessionId?: string;
  ownerId: string;
  username: string;
  displayName: string;
  mode: Mode;
  expiresAt: string;
  serverTime: string;
  status: string;
  permissions: string[];
}

export interface Preferences {
  theme: 'dark' | 'light' | 'system';
  compact: boolean;
  tabTitle: string | null;
  tabIcon: string | null;
  notificationPreviews: boolean;
}

export const tabIcons = ['circle', 'sparkle', 'moon', 'gamepad'] as const;
export const ADMIN_PASSWORD_CHANGED = 'admin-password-changed';
const tabGlyphs: Record<string, string> = { circle: '●', sparkle: '✦', moon: '☾', gamepad: '✚' };

@Injectable({ providedIn: 'root' })
export class Api {
  private readonly http = inject(HttpClient);
  private readonly config = inject(RUNTIME_CONFIG);

  get origin(): string { return this.config.apiOrigin; }
  get hubOrigin(): string { return this.config.hubOrigin || this.origin; }

  get<T>(path: string) { return this.request<T>('GET', path); }
  post<T>(path: string, body: unknown = {}) { return this.request<T>('POST', path, body); }
  put<T>(path: string, body: unknown) { return this.request<T>('PUT', path, body); }
  upload<T>(path: string, body: Blob) { return this.request<T>('PUT', path, body, 120_000); }
  patch<T>(path: string, body: unknown) { return this.request<T>('PATCH', path, body); }
  delete<T>(path: string) { return this.request<T>('DELETE', path); }

  postFile(path: string, body: unknown) {
    return firstValueFrom(this.http.post(this.origin + '/api/v1' + path, body, {
      withCredentials: true, responseType: 'blob',
    }).pipe(timeout(35000)));
  }

  private request<T>(method: string, path: string, body?: unknown, timeoutMs = 35_000): Promise<T> {
    return firstValueFrom(this.http.request<T>(method, this.origin + '/api/v1' + path, {
      body,
      withCredentials: true,
    }).pipe(timeout(timeoutMs)));
  }
}

export function errorMessage(error: unknown, fallback = 'Something went wrong. Please try again.'): string {
  if (!(error instanceof HttpErrorResponse)) {
    return error instanceof Error && error.name === 'TimeoutError'
      ? 'The server is taking longer than expected. Please try again shortly.'
      : fallback;
  }
  if (error.status === 503 && error.error?.title === 'Email delivery is unavailable.') {
    return 'Email delivery is currently unavailable. Please contact the site administrator.';
  }
  if (error.status === 0 || error.status === 502 || error.status === 503) {
    return 'The server is waking up or the connection was interrupted. Please try again shortly.';
  }
  if (error.status === 401) return 'Those credentials could not be verified, or your session expired.';
  if (error.status === 429) return 'Too many attempts. Please wait before trying again.';
  const details = error.error;
  if (details?.errors && typeof details.errors === 'object') {
    const errors = Object.values(details.errors).flat().filter((value): value is string => typeof value === 'string');
    if (errors.length) return errors.join(' ');
  }
  return [details?.detail, details?.message, details?.title].find(value => typeof value === 'string') ?? fallback;
}

export function homeFor(mode: Mode): string {
  switch (mode) {
    case 'main': return '/app';
    case 'demo': return '/demo';
    case 'admin': return '/admin';
    case 'super': return '/super-admin';
    case 'limited': return '/account/status';
  }
}

export function query(params: Record<string, string | number | undefined | null>): string {
  const result = new URLSearchParams();
  for (const [key, value] of Object.entries(params)) {
    if (value !== undefined && value !== null && value !== '') result.set(key, String(value));
  }
  return result.size ? '?' + result.toString() : '';
}

@Injectable({ providedIn: 'root' })
export class SessionStore {
  private readonly api = inject(Api);
  private readonly router = inject(Router);
  private readonly destroyed = inject(DestroyRef);
  private readonly channel = typeof BroadcastChannel === 'undefined' ? null : new BroadcastChannel('fcm-auth');
  private readonly clock = signal(Date.now());
  private readonly serverOffset = signal(0);
  private pending?: Promise<Session | null>;
  private generation = 0;
  private authMutations = 0;
  private deviceTransfer: string | null = null;
  private nextRestoreAttempt = 0;
  readonly current = signal<Session | null>(null);
  readonly preferences = signal<Preferences | null>(null);
  readonly unauthorized = signal(false);
  readonly milliseconds = computed(() => {
    const active = this.current();
    return active ? Math.max(0, Date.parse(active.expiresAt) - this.clock() - this.serverOffset()) : 0;
  });

  constructor() {
    const timer = setInterval(() => {
      this.clock.set(Date.now());
      if (this.current() && this.milliseconds() <= 0) {
        if (this.canRestoreMobile() && !this.authMutations) {
          if (document.visibilityState === 'visible' && !this.pending && Date.now() >= this.nextRestoreAttempt) {
            this.nextRestoreAttempt = Date.now() + 15000;
            void this.refresh().catch(() => undefined);
          }
        } else this.expire();
      }
    }, 1000);
    this.channel?.addEventListener('message', event => {
      const active = this.current();
      if (!active || event.data?.id !== (active.sessionId ?? active.id)) return;
      if (event.data?.type === 'logout') this.expire(false);
      if (event.data?.type === 'extend') void this.refresh().catch(() => undefined);
    });
    const displayMedia = matchMedia('(prefers-color-scheme: light)');
    const schemeChange = () => this.updateAppearance();
    displayMedia.addEventListener('change', schemeChange);
    this.destroyed.onDestroy(() => {
      clearInterval(timer);
      this.channel?.close();
      displayMedia.removeEventListener('change', schemeChange);
    });
  }

  ensure(): Promise<Session | null> {
    return this.current() ? Promise.resolve(this.current()) : this.refresh();
  }

  holdDeviceTransfer(token: string) { this.deviceTransfer = token; }

  takeDeviceTransfer() {
    const token = this.deviceTransfer;
    this.deviceTransfer = null;
    return token;
  }

  refresh(): Promise<Session | null> {
    if (this.pending) return this.pending;
    const generation = this.generation;
    this.pending = this.readSession()
      .then(session => {
        if (this.generation === generation) {
          const sameAccount = this.current()?.id === session.id && this.current()?.mode === session.mode;
          this.accept(session, !sameAccount);
        }
        return this.current();
      })
      .catch((error: unknown) => {
        if (error instanceof HttpErrorResponse && error.status === 401) {
          if (this.generation === generation && this.current()) this.expire();
          return null;
        }
        throw error;
      })
      .finally(() => { this.pending = undefined; });
    return this.pending;
  }

  private canRestoreMobile() {
    const mode = this.current()?.mode;
    return isInstalledApp() && (!mode || mode === 'main') && !/^\/(?:admin|super-admin)(?:\/|$)/.test(location.pathname);
  }

  private async readSession() {
    try {
      return await this.api.get<Session>('/auth/session');
    } catch (error) {
      if (!(error instanceof HttpErrorResponse) || error.status !== 401 || this.authMutations || !this.canRestoreMobile()) throw error;
      if (!navigator.locks) return this.api.post<Session>('/auth/trusted-mobile/refresh');
      return navigator.locks.request('fcm-trusted-session', async () => {
        // Another open tab may have rotated the cookie while this one waited.
        try { return await this.api.get<Session>('/auth/session'); }
        catch (retry) {
          if (!(retry instanceof HttpErrorResponse) || retry.status !== 401) throw retry;
          return this.api.post<Session>('/auth/trusted-mobile/refresh');
        }
      });
    }
  }

  async login(username: string, password: string, durationMinutes: number, admin: boolean, code?: string,
    location?: SignInLocation, shareLocation = true) {
    return this.authenticate(admin ? '/admin/login' : '/auth/login', { username, password, durationMinutes, code, location, shareLocation });
  }

  async loginWithPasskey(challengeId: string, credential: unknown, location?: SignInLocation, shareLocation = true) {
    return this.authenticate('/auth/passkeys/sign-in/complete', { challengeId, credential, location, shareLocation });
  }

  async elevate(username: string, password: string, code: string) {
    return this.authenticate('/admin/elevate', { username, password, code });
  }

  async exitElevation() {
    return this.authenticate('/super-admin/exit', {});
  }

  async extend(durationMinutes: number) {
    const active = this.current();
    const session = await this.api.post<Session>('/auth/extend', { durationMinutes });
    const current = this.current();
    if ((current?.sessionId ?? current?.id) === (active?.sessionId ?? active?.id)) {
      this.accept(session, false);
      this.channel?.postMessage({ type: 'extend', id: session.sessionId ?? session.id });
    }
  }

  async changeMemberPassword(currentPassword: string, newPassword: string) {
    const active = this.current();
    const generation = this.generation;
    this.authMutations++;
    try {
      await this.api.post<void>('/auth/password', { currentPassword, newPassword });
      if (this.generation !== generation) return;
      this.reset(false);
      this.unauthorized.set(false);
      this.channel?.postMessage({ type: 'logout', id: active?.sessionId ?? active?.id });
    } finally {
      this.authMutations--;
    }
  }

  async changeAdminPassword(currentPassword: string, newPassword: string) {
    const active = this.current();
    const generation = this.generation;
    this.authMutations++;
    try {
      await this.api.post<void>('/admin/password', { currentPassword, newPassword });
      if (this.generation !== generation) return;
      this.reset(false);
      this.unauthorized.set(false);
      this.channel?.postMessage({ type: 'logout', id: active?.sessionId ?? active?.id });
      await this.router.navigateByUrl('/admin/login', { replaceUrl: true, info: ADMIN_PASSWORD_CHANGED });
    } finally {
      this.authMutations--;
    }
  }

  async logout(options: { preserveResume?: boolean; to?: string } = {}) {
    const active = this.current();
    this.authMutations++;
    try {
      await this.api.post<void>('/auth/logout');
      this.channel?.postMessage({ type: 'logout', id: active?.sessionId ?? active?.id });
      this.reset(options.preserveResume ?? false);
      void this.router.navigateByUrl(options.to ?? (active?.mode === 'admin' || active?.mode === 'super' ? '/admin/login' : '/login'), { replaceUrl: true });
    } finally {
      this.authMutations--;
    }
  }

  expire(notify = true) {
    const active = this.current();
    if (!active || this.authMutations) return;
    if (notify) this.channel?.postMessage({ type: 'logout', id: active.sessionId ?? active.id });
    this.reset(false);
    this.unauthorized.set(true);
    void this.router.navigateByUrl(active.mode === 'admin' || active.mode === 'super' ? '/admin/login' : '/login', { replaceUrl: true });
  }

  async savePreferences(preferences: Preferences) {
    const generation = this.generation;
    const saved = await this.api.put<Preferences>('/preferences', preferences);
    if (this.generation === generation) {
      this.preferences.set(saved ?? preferences);
      this.updateAppearance();
    }
  }

  private async authenticate(path: string, body: unknown) {
    const generation = ++this.generation;
    this.authMutations++;
    try {
      const session = await this.api.post<Session>(path, body);
      if (this.generation === generation) this.accept(session, true);
      return session;
    } finally {
      this.authMutations--;
    }
  }

  private accept(session: Session, loadPreferences: boolean) {
    this.serverOffset.set(Date.parse(session.serverTime) - Date.now());
    this.clock.set(Date.now());
    this.unauthorized.set(false);
    this.current.set(session);
    if (!loadPreferences) return;
    this.preferences.set(null);
    this.updateAppearance();
    if (session.mode !== 'main') return;
    const generation = this.generation;
    void this.api.get<Preferences>('/preferences').then(preferences => {
      if (generation !== this.generation || this.current()?.id !== session.id) return;
      this.preferences.set(preferences);
      this.updateAppearance();
    }).catch(() => undefined);
  }

  private reset(preserveResume: boolean) {
    this.generation++;
    this.current.set(null);
    this.preferences.set(null);
    this.deviceTransfer = null;
    if (!preserveResume) sessionStorage.removeItem('fcm:room-resume');
    this.updateAppearance();
  }

  private updateAppearance() {
    const preferences = this.preferences();
    const light = preferences?.theme === 'light'
      || (preferences?.theme === 'system' && matchMedia('(prefers-color-scheme: light)').matches);
    document.documentElement.dataset['theme'] = light ? 'light' : 'dark';
    document.documentElement.dataset['density'] = preferences?.compact ? 'compact' : 'comfortable';
    document.title = preferences?.tabTitle?.trim() || 'FCM · Your friends, together.';
    const favicon = document.querySelector<HTMLLinkElement>('link[rel="icon"]');
    if (!favicon) return;
    const glyph = preferences?.tabIcon ? tabGlyphs[preferences.tabIcon] : null;
    if (!glyph) {
      favicon.href = '/favicon.ico';
      return;
    }
    const canvas = document.createElement('canvas');
    canvas.width = canvas.height = 32;
    const ctx = canvas.getContext('2d');
    if (!ctx) return;
    ctx.fillStyle = '#1a1823';
    ctx.fillRect(0, 0, 32, 32);
    ctx.fillStyle = '#c8f77d';
    ctx.font = '22px sans-serif';
    ctx.textAlign = 'center';
    ctx.textBaseline = 'middle';
    ctx.fillText(glyph, 16, 17);
    favicon.href = canvas.toDataURL('image/png');
  }
}

export interface SignInLocation { latitude: number; longitude: number; accuracy: number }

export function requireMode(...allowed: Mode[]): CanActivateFn {
  return async (_, state) => {
    const store = inject(SessionStore);
    const router = inject(Router);
    try {
      const session = await store.ensure();
      if (session) return allowed.includes(session.mode) ? true : router.parseUrl(homeFor(session.mode));
      return router.createUrlTree([allowed.some(mode => mode === 'admin' || mode === 'super') ? '/admin/login' : '/login'],
        { queryParams: { returnTo: state.url } });
    } catch {
      return router.createUrlTree([allowed.some(mode => mode === 'admin' || mode === 'super') ? '/admin/login' : '/login'],
        { queryParams: { returnTo: state.url, unavailable: '1' } });
    }
  };
}
