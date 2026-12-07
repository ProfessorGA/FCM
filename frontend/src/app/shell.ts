import { afterNextRender, Component, computed, effect, HostListener, inject, signal } from '@angular/core';
import { DecimalPipe } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import {
  Activity, Bell, CircleHelp, Coins, Compass, DoorOpen, Gamepad2, Globe2, LayoutGrid, ListChecks,
  LockKeyhole, LucideAngularModule, Menu, MessageCircle, Monitor, Palette, Search, Settings2,
  Shield, Sparkles, Ticket, Users, X,
} from 'lucide-angular';
import { Api, errorMessage, Mode, SessionStore } from './core';
import { Pwa } from './pwa';
import { Realtime } from './realtime';
import { LocationPreference } from './location-preference';
import { AvatarFrame, WalletCosmetics } from './wallet-cosmetics';
import { WalletBalance } from './wallet-balance';
import { ChatPreload } from './chat-preload';
import { AppUpdate } from './app-update';

const mainNavigation = [
  { label: 'Overview', path: '/app', icon: LayoutGrid, exact: true },
  { label: 'Chats', path: '/app/chats', icon: MessageCircle },
  { label: 'Friends', path: '/app/friends', icon: Users },
  { label: 'Games', path: '/app/games', icon: Gamepad2 },
  { label: 'Invitations', path: '/app/invitations', icon: Ticket },
  { label: 'Explore', path: '/app/explore', icon: Compass },
  { label: 'Planner', path: '/app/planner', icon: ListChecks },
];
const mainTools = [
  { label: 'Activity', path: '/app/activity', icon: Activity },
  { label: 'Settings', path: '/app/profile', icon: Settings2 },
  { label: 'Support tickets', path: '/app/support', icon: ListChecks },
  { label: 'Peace Zone', path: '/app/peace', icon: Compass },
  { label: 'Creative Studio', path: '/app/studio', icon: Palette },
  { label: 'Daily challenges', path: '/app/challenges', icon: Sparkles },
  { label: 'Cosmetic shop', path: '/app/shop', icon: Coins },
  { label: 'What’s Next', path: '/app/roadmap', icon: ListChecks },
  { label: 'Help & feedback', path: '/app/help', icon: CircleHelp },
];
const demoNavigation = [
  { label: 'Games', path: '/demo', icon: Gamepad2, exact: true },
  { label: 'Invitations', path: '/demo/invitations', icon: Ticket },
  { label: 'Game stats', path: '/demo/game-stats', icon: Activity },
];
function adminNav(mode: Mode) {
  const path = '/' + (mode === 'super' ? 'super-admin' : 'admin');
  return [
    { label: 'Overview', path, icon: LayoutGrid, exact: true },
    { label: 'Users', path: path + '/users', icon: Users },
    { label: 'Reports & support', path: path + '/support', icon: ListChecks },
    { label: 'Support tickets', path: path + '/tickets', icon: ListChecks },
    { label: 'Password recovery', path: path + '/password-recovery', icon: LockKeyhole },
    { label: 'Game monitoring', path: path + '/games', icon: Gamepad2 },
    { label: 'System health', path: path + '/health', icon: Activity },
    { label: 'Profile & security', path: path + '/profile', icon: Settings2 },
    ...(mode === 'super' ? [
      { label: 'Admin accounts', path: path + '/admins', icon: Shield },
      { label: 'Privacy requests', path: path + '/privacy-requests', icon: ListChecks },
      { label: 'Coin management', path: path + '/wallet', icon: Coins },
      { label: 'Group moderation', path: path + '/groups', icon: Globe2 },
      { label: 'Platform settings', path: path + '/settings', icon: Settings2 },
      { label: 'Roadmap', path: path + '/roadmap', icon: ListChecks },
    ] : []),
    mode === 'super'
      ? { label: 'Audit log', path: path + '/audit', icon: LockKeyhole }
      : { label: 'Elevate access', path: path + '/elevate', icon: LockKeyhole },
  ];
}

@Component({
  selector: 'fcm-shell',
  imports: [DecimalPipe, FormsModule, RouterLink, RouterLinkActive, RouterOutlet, LucideAngularModule, LocationPreference, AvatarFrame],
  templateUrl: './shell.html',
})
export class Shell {
  readonly update = inject(AppUpdate);
  private readonly pwa = inject(Pwa);
  private readonly router = inject(Router);
  private readonly api = inject(Api);
  readonly session = inject(SessionStore);
  readonly realtime = inject(Realtime);
  readonly cosmetics = inject(WalletCosmetics);
  readonly balance = inject(WalletBalance).value;
  readonly chatPreload = inject(ChatPreload);
  readonly mode = computed(() => this.session.current()?.mode ?? 'main');
  readonly links = computed(() => {
    const mode = this.mode();
    return mode === 'main' ? mainNavigation : mode === 'demo' ? demoNavigation : adminNav(mode);
  });
  readonly tools = mainTools;
  readonly icons = { Activity, Bell, Coins, Compass, DoorOpen, LockKeyhole, Menu, MessageCircle, Monitor, Palette, Search, Shield, Sparkles, X };
  readonly nowLabel = computed(() => {
    const state = this.realtime.state();
    return ({
      connected: 'Connected', connecting: 'Connecting', degraded: 'Connection interrupted',
      reconnecting: 'Reconnecting', syncing: 'Syncing', offline: 'Offline', expired: 'Session ended',
    })[state];
  });
  readonly remaining = computed(() => {
    const seconds = Math.ceil(this.session.milliseconds() / 1000);
    return Math.floor(seconds / 60) + ':' + String(seconds % 60).padStart(2, '0');
  });
  readonly expanded = signal(false);
  readonly compactNavigation = signal(false);
  readonly accountMenu = signal(false);
  readonly extendOpen = signal(false);
  readonly busy = signal(false);
  readonly message = signal('');
  extendMinutes = 15;

  constructor() {
    if (this.mode() === 'main') {
      void this.realtime.refreshUnreadNotifications().catch(() => undefined);
      void this.realtime.refreshUnreadChats().catch(() => undefined);
      afterNextRender(() => {
        if (!this.router.url.startsWith('/app/chats') && !this.router.url.startsWith('/app/groups')) this.chatPreload.warm();
      });
    }
    this.recordWalletOpen();
    effect(onCleanup => {
      if (this.mode() !== 'main' || !this.realtime.chatNotice()) return;
      const timer = setTimeout(() => this.realtime.chatNotice.set(null), 8000);
      onCleanup(() => clearTimeout(timer));
    });
    effect(() => {
      const remaining = this.session.milliseconds();
      if (remaining > 0 && remaining <= 120000) this.extendOpen.set(true);
    });
  }

  chatsLabel() {
    const total = this.realtime.unreadChats().total;
    return total ? `Chats, ${total} unread` : 'Chats';
  }

  isCurrentSection(url: string) {
    if (url === '/app') return this.routeIs(url);
    return this.router.isActive(url, {
      paths: 'subset', queryParams: 'ignored', matrixParams: 'ignored', fragment: 'ignored',
    }) || url === '/app/chats' && this.onGroupTab();
  }

  onGroupTab() { return this.routeIs('/app/groups'); }

  incomingChat() {
    const notice = this.realtime.chatNotice();
    return notice && !this.routeIs('/app/chats/' + notice.conversationId) ? notice : null;
  }

  private routeIs(url: string) {
    return this.router.isActive(url, { paths: 'exact', queryParams: 'ignored', matrixParams: 'ignored', fragment: 'ignored' });
  }

  @HostListener('document:keydown', ['$event'])
  openQuickSearch(event: KeyboardEvent) {
    if (this.mode() !== 'main' || !(event.ctrlKey || event.metaKey) || event.key.toLowerCase() !== 'k') return;
    event.preventDefault();
    void this.router.navigateByUrl('/app/search').then(() => {
      requestAnimationFrame(() => document.getElementById('people-query')?.focus());
    });
  }

  @HostListener('document:keydown.escape')
  closeMenus() {
    this.expanded.set(false);
    this.accountMenu.set(false);
    this.extendOpen.set(false);
  }

  @HostListener('document:visibilitychange')
  recordWalletOpen() {
    if (document.visibilityState === 'visible' && ['main', 'demo'].includes(this.mode()))
      void this.api.post('/wallet/open').catch(() => undefined);
  }

  async extend() {
    this.busy.set(true);
    this.message.set('');
    try {
      await this.session.extend(this.extendMinutes);
      this.extendOpen.set(false);
    } catch (error) {
      this.message.set(errorMessage(error));
    } finally {
      this.busy.set(false);
    }
  }

  async logout() {
    this.busy.set(true);
    this.message.set('');
    try {
      if (this.mode() === 'main') await this.pwa.unsubscribe().catch(() => undefined);
      await this.session.logout();
    } catch (error) {
      this.message.set(errorMessage(error, 'Sign out could not be confirmed. Try again when connected.'));
    } finally {
      this.busy.set(false);
    }
  }

  async exitElevation() {
    if (this.busy()) return;
    this.busy.set(true);
    this.message.set('');
    try {
      await this.session.exitElevation();
      await this.router.navigateByUrl('/admin', { replaceUrl: true });
    } catch (error) { this.message.set(errorMessage(error)); }
    finally { this.busy.set(false); }
  }
}
