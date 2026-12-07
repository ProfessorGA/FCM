import { effect, inject, Injectable, signal } from '@angular/core';
import { NavigationEnd, Router } from '@angular/router';
import { Api, SessionStore } from './core';

const publicPages: Record<string, string> = {
  '/': 'landing', '/login': 'login', '/register': 'register', '/privacy': 'privacy', '/help': 'help',
};

export function analyticsPage(url: string, main: boolean): string | undefined {
  const path = url.split(/[?#]/, 1)[0];
  if (!main) return publicPages[path];
  if (path === '/app') return 'dashboard';
  if (!path.startsWith('/app/')) return undefined;
  const area = path.split('/')[2];
  if (['friends', 'requests', 'search', 'blocked'].includes(area)) return 'friends';
  if (['chats', 'groups'].includes(area)) return 'chat';
  if (['games', 'join', 'game-stats'].includes(area)) return 'games';
  if (['explore', 'planner', 'studio', 'wallet', 'shop', 'challenges', 'invitations', 'notifications',
    'support', 'peace', 'roadmap'].includes(area)) return area;
  if (['profile', 'privacy', 'devices', 'appearance', 'notification-settings'].includes(area)) return 'settings';
  return undefined;
}

@Injectable({ providedIn: 'root' })
export class Analytics {
  private readonly api = inject(Api);
  private readonly router = inject(Router);
  private readonly session = inject(SessionStore);
  private registeredAccepted = false;
  private currentAccount = '';
  private previous?: { page: string; type: 'guest' | 'registered'; start: number; account: string };
  readonly guestAccepted = signal(false);
  readonly guestAvailable = signal(true);

  constructor() {
    this.router.events.subscribe(event => {
      if (event instanceof NavigationEnd) this.transition(event.urlAfterRedirects);
    });
    effect(() => {
      const active = this.session.current();
      const account = active?.mode === 'main' ? active.id : '';
      if (this.currentAccount === account) return;
      this.currentAccount = account;
      this.registeredAccepted = false;
      if (!account) return;
      void this.api.get<{ analyticsAccepted: boolean }>('/privacy').then(value => {
        if (this.currentAccount === account) this.setRegisteredConsent(value.analyticsAccepted);
      }).catch(() => undefined);
    });
    try {
      if (localStorage.getItem('fcm:guest-analytics') === 'yes') void this.loadGuestConsent().catch(() => undefined);
    } catch { /* Browsers may disable local storage. */ }
  }

  async loadGuestConsent() {
    const value = await this.api.get<{ accepted: boolean; enabled?: boolean }>('/analytics/guest-consent');
    this.guestAvailable.set(value.enabled !== false);
    this.applyGuestConsent(value.accepted && this.guestAvailable());
  }

  async saveGuestConsent(accepted: boolean) {
    await this.api.post('/analytics/guest-consent', { accepted });
    await this.loadGuestConsent();
  }

  setRegisteredConsent(accepted: boolean) {
    this.registeredAccepted = accepted;
    this.previous = undefined;
    this.transition(this.router.url);
  }

  private applyGuestConsent(accepted: boolean) {
    this.guestAccepted.set(accepted);
    try {
      if (accepted) localStorage.setItem('fcm:guest-analytics', 'yes');
      else localStorage.removeItem('fcm:guest-analytics');
    } catch { /* The preference remains valid for this page. */ }
    if (!this.session.current()) {
      this.previous = undefined;
      this.transition(this.router.url);
    }
  }

  private transition(url: string) {
    const active = this.session.current();
    const current = active?.mode === 'main' ? this.registeredAccepted ? 'registered' : undefined
      : !active && this.guestAccepted() ? 'guest' : undefined;
    const account = active?.id ?? '';
    const page = current ? analyticsPage(url, current === 'registered') : undefined;
    const previous = this.previous;
    if (previous?.page === page && previous?.type === current && previous?.account === account) return;
    const now = performance.now();
    this.previous = current && page ? { page, type: current, start: now, account } : undefined;
    if (previous && previous.type === current && previous.account === account) {
      const durationSeconds = Math.min(1800, Math.floor((now - previous.start) / 1000));
      const path = current === 'guest' ? '/analytics/guest-events' : '/analytics/activity';
      void this.api.post(path, { page: previous.page, durationSeconds }).catch(() => undefined);
    }
  }
}
