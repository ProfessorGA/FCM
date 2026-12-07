import { DatePipe } from '@angular/common';
import { Component, computed, DestroyRef, effect, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink, RouterLinkActive } from '@angular/router';
import {
  Activity, Bell, Gamepad2, Inbox, LockKeyhole, LucideAngularModule, MessageCircle, Monitor,
  Search, Settings2, Shield, UserPlus, Users,
} from 'lucide-angular';
import { Api, errorMessage, Preferences, query, SessionStore, tabIcons } from './core';
import { Pwa, PushSettings } from './pwa';
import { Analytics } from './analytics';
import { Passkeys } from './passkeys';
import { DataRights } from './data-rights';
import { Realtime } from './realtime';
import { LocationPreference } from './location-preference';
import { TrustedMobile } from './trusted-mobile';
import { PresenceBadge } from './presence-badge';
import { PushDiagnostics } from './push-diagnostics';

export interface Person { id: string; username: string; displayName: string }
interface FriendRequest { id: string; user: Person; status: string; createdAt: string }
export interface Friends {
  friends: Person[];
  received: FriendRequest[];
  sent: FriendRequest[];
  blocked: Person[];
}
interface Profile extends Person {
  fullName: string; email: string | null; status: string; discoverable: boolean; requireTrustedHistory?: boolean;
  contactEmail: string | null; contactPhone: string | null; contactSubmittedAt: string | null;
}
interface Privacy { version: string; essential: boolean; analyticsAccepted: boolean; presenceAnalyticsAccepted?: boolean }
interface Device { id: string; label: string; createdAt: string; isCurrent: boolean }
interface ActiveSession extends Device { lastSeenAt: string; expiresAt: string }
interface SecurityEvent { id: string; kind: string; occurredAt: string }
interface ActivityEvent {
  id: string; kind: string; title: string; createdAt: string;
  accountName?: string | null; actorName?: string | null; contextName?: string | null; amount?: number | null;
}
interface Notification extends ActivityEvent { readAt: string | null; referenceId: string | null }
interface Transfer { token: string; expiresAt: string }
interface GroupInvite { id: string; conversationId: string; title: string; expiresAt: string }
interface MfaSetup { secret: string; otpauthUri: string; expiresAt: string }

const headings: Record<string, [string, string]> = {
  friends: ['Friends', 'Manage the people in your circle and your friend requests.'],
  search: ['Find friends', 'Search for friends who allow discovery by username.'],
  notifications: ['Notifications', 'Account, social, and game updates.'],
  activity: ['Activity', 'Recent activity recorded for your account.'],
  privacy: ['Privacy center', 'Review what FCM collects and set your consent preferences.'],
  devices: ['Devices & sessions', 'Manage where your account is signed in.'],
  profile: ['Profile', 'Manage your contact details, display name, and sign-in settings.'],
  appearance: ['Appearance', 'Make your workspace comfortable for you.'],
  'notification-settings': ['Notification settings', 'Choose what may appear in a notification preview.'],
  blocked: ['Blocked users', 'Review the accounts you’ve blocked.'],
  help: ['Help & feedback', 'Get help with your account or send a note to support.'],
};

@Component({
  selector: 'fcm-workspace',
  imports: [DatePipe, FormsModule, RouterLink, RouterLinkActive, LucideAngularModule, Passkeys, DataRights, LocationPreference,
    TrustedMobile, PresenceBadge, PushDiagnostics],
  templateUrl: './workspace.html',
})
export class Workspace {
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  readonly realtime = inject(Realtime);
  private readonly destroyed = inject(DestroyRef);
  private readonly analytics = inject(Analytics);
  readonly session = inject(SessionStore);
  readonly pwa = inject(Pwa);
  readonly page = this.route.snapshot.data['page'] as string;
  readonly heading = headings[this.page];
  readonly icons = { Activity, Bell, Gamepad2, Inbox, LockKeyhole, MessageCircle, Monitor, Search, Settings2, Shield, UserPlus, Users };
  readonly preferences = signal<Preferences>({ theme: 'dark', compact: false, tabTitle: '', tabIcon: '', notificationPreviews: false });
  readonly tabIcons = tabIcons;
  readonly loading = signal(true);
  readonly actionPending = signal(false);
  readonly problem = signal('');
  readonly feedback = signal('');
  readonly friends = signal<Friends | null>(null);
  readonly found = signal<Person[] | null>(null);
  readonly profile = signal<Profile | null>(null);
  readonly privacy = signal<Privacy | null>(null);
  readonly devices = signal<Device[]>([]);
  readonly sessions = signal<ActiveSession[]>([]);
  readonly alerts = signal<SecurityEvent[]>([]);
  readonly activity = signal<ActivityEvent[]>([]);
  readonly notifications = signal<Notification[]>([]);
  readonly groupInvites = signal<GroupInvite[]>([]);
  readonly transfer = signal<Transfer | null>(null);
  readonly trustedHere = computed(() => this.devices().some(device => device.isCurrent));
  readonly deviceLink = computed(() => {
    const token = this.transfer()?.token;
    return token ? new URL('/login#connect-device=' + token, location.origin).href : '';
  });
  readonly pushSettings = signal<PushSettings | null>(null);
  readonly pushSubscribed = signal(false);
  readonly mfaEnabled = signal<boolean | null>(null);
  readonly mfaSetup = signal<MfaSetup | null>(null);
  readonly mfaRecovery = signal<string[]>([]);
  readonly firstName = computed(() => this.session.current()?.displayName.split(' ')[0] ?? '');
  readonly requestPath = this.route.snapshot.routeConfig?.path === 'requests';
  searchText = this.route.snapshot.queryParamMap.get('q') ?? '';
  deviceLabel = '';
  recoveryCode = '';
  demoUsername = '';
  demoPassword = '';
  demoName = '';
  contactEmail = '';
  contactPhone = '';
  mfaPassword = '';
  mfaCode = '';
  reportUser: Person | null = null;
  reportDetails = '';
  supportText = '';

  constructor() {
    if (this.page === 'devices') this.recoveryCode = this.session.takeDeviceTransfer() ?? '';
    const stopSync = this.realtime.syncWith(async () => {
      if (this.page === 'notifications') await this.loadNotifications();
      if (this.page === 'friends' || this.page === 'overview') await this.loadFriends();
    });
    this.destroyed.onDestroy(stopSync);
    effect(() => {
      const event = this.realtime.event();
      if (event?.name === 'NotificationCreated') {
        if (this.page === 'friends' || this.page === 'overview') void this.loadFriends().catch(() => undefined);
      }
      if (this.page === 'notifications' && (event?.name === 'NotificationCreated' || event?.name === 'NotificationRead'))
        void this.loadNotifications().catch(() => undefined);
    });
    const initial = this.session.preferences();
    if (initial) this.preferences.set(initial);
    void this.load();
  }

  async load() {
    this.loading.set(true);
    this.problem.set('');
    try {
      switch (this.page) {
        case 'overview':
          void this.session.refresh().catch(() => undefined);
          await this.loadFriends();
          break;
        case 'friends':
        case 'blocked': await this.loadFriends(); break;
        case 'search': if (this.searchText) await this.search(false); break;
        case 'profile': {
          const profile = await this.api.get<Profile>('/users/me');
          this.profile.set(profile);
          this.setContactFields(profile);
          void this.api.get<{ enabled: boolean }>('/auth/mfa').then(value => this.mfaEnabled.set(value.enabled)).catch(() => undefined);
          break;
        }
        case 'privacy': this.privacy.set(await this.api.get<Privacy>('/privacy')); break;
        case 'devices': await Promise.all([this.loadDevices(), this.api.get<Profile>('/users/me').then(profile => this.profile.set(profile))]); break;
        case 'activity': this.activity.set(await this.api.get<ActivityEvent[]>('/activity')); break;
        case 'notifications': await this.loadNotifications(); break;
        case 'appearance': this.preferences.set(await this.api.get<Preferences>('/preferences')); break;
        case 'notification-settings':
          this.preferences.set(await this.api.get<Preferences>('/preferences'));
          this.pushSettings.set(await this.pwa.settings());
          this.pushSubscribed.set(await this.pwa.isSubscribed());
          break;
      }
    } catch (error) {
      this.problem.set(errorMessage(error));
    } finally {
      this.loading.set(false);
    }
  }

  async search(showFeedback = true) {
    if (this.searchText.trim().length < 2) return;
    await this.run(async () => {
      this.found.set(await this.api.get<Person[]>('/users/search' + query({ q: this.searchText.trim() })));
      if (showFeedback) void this.router.navigate([], { relativeTo: this.route, queryParams: { q: this.searchText.trim() }, replaceUrl: true });
    });
  }

  async request(person: Person) {
    await this.run(async () => {
      await this.api.post('/friends/requests', { username: person.username });
      this.feedback.set('Friend request sent to ' + person.displayName + '.');
      if (this.friends()) await this.loadFriends();
    });
  }

  async requestAction(id: string, action: 'accept' | 'reject' | 'cancel') {
    await this.run(async () => {
      await this.api.patch('/friends/requests/' + id, { action });
      await this.loadFriends();
    });
  }

  async openChat(person: Person) {
    await this.run(async () => {
      const conversation = await this.api.post<{ id: string }>('/conversations/direct', { userId: person.id });
      await this.router.navigate(['/app/chats', conversation.id]);
    });
  }

  async block(person: Person, blocked: boolean) {
    await this.run(async () => {
      if (blocked) await this.api.post('/friends/blocks/' + person.id);
      else await this.api.delete('/friends/blocks/' + person.id);
      this.feedback.set(blocked ? 'User blocked.' : 'User unblocked.');
      if (this.friends()) await this.loadFriends();
    });
  }

  async report() {
    const person = this.reportUser;
    if (!person) return;
    await this.run(async () => {
      await this.api.post('/friends/reports/' + person.id, { details: this.reportDetails.trim() });
      this.reportDetails = '';
      this.reportUser = null;
      this.feedback.set('Report sent to support.');
    });
  }

  async saveProfile() {
    const value = this.profile();
    if (!value) return;
    await this.run(async () => {
      const profile = await this.api.patch<Profile>('/users/me', {
        displayName: value.displayName.trim(), fullName: value.fullName.trim(), discoverable: value.discoverable,
      });
      if (profile) this.profile.set(profile);
      await this.session.refresh();
      this.feedback.set('Profile saved.');
    });
  }

  async submitContactReview() {
    const email = this.contactEmail.trim();
    const phone = this.contactPhone.trim();
    if (!email || !phone) return;
    await this.run(async () => {
      const profile = await this.api.put<Profile>('/users/me/contact-review', { email, phone });
      this.profile.set(profile);
      this.setContactFields(profile);
      this.feedback.set(profile.status === 'approved' ? 'Contact details are already approved.' : 'Contact details saved for Admin review.');
      await this.session.refresh().catch(() => undefined);
    });
  }

  async createDemo() {
    await this.run(async () => {
      await this.api.post('/auth/demo', { username: this.demoUsername.trim(), password: this.demoPassword, displayName: this.demoName.trim() });
      this.demoUsername = this.demoPassword = this.demoName = '';
      this.feedback.set('Game-only credentials saved. Use them on the same sign-in page.');
    });
  }

  async beginMfa() {
    await this.run(async () => {
      this.mfaSetup.set(await this.api.post<MfaSetup>('/auth/mfa/setup', { password: this.mfaPassword }));
    });
  }

  async changeMfa() {
    const disable = this.mfaEnabled();
    await this.run(async () => {
      const result = await this.api.post<{ enabled: boolean; recoveryCodes?: string[] }>(
        disable ? '/auth/mfa/disable' : '/auth/mfa/confirm', { password: this.mfaPassword, code: this.mfaCode.trim() });
      this.mfaEnabled.set(result.enabled);
      this.mfaSetup.set(null);
      this.mfaRecovery.set(result.recoveryCodes ?? []);
      this.mfaPassword = this.mfaCode = '';
      this.feedback.set(result.enabled ? 'Two-step verification is on.' : 'Two-step verification is off.');
    });
  }

  async savePrivacy() {
    const value = this.privacy();
    if (!value) return;
    await this.run(async () => {
      const privacy = await this.api.put<Privacy>('/privacy', {
        analyticsAccepted: value.analyticsAccepted, presenceAnalyticsAccepted: value.presenceAnalyticsAccepted ?? false,
      });
      if (privacy) this.privacy.set(privacy);
      this.analytics.setRegisteredConsent(privacy?.analyticsAccepted ?? value.analyticsAccepted);
      this.feedback.set('Consent saved.');
    });
  }

  async savePreferences() {
    await this.run(async () => {
      await this.session.savePreferences(this.preferences());
      const push = this.pushSettings();
      if (this.page === 'notification-settings' && push) await this.pwa.saveCategories(push.categories);
      this.feedback.set('Preferences saved.');
    });
  }

  async togglePush() {
    const publicKey = this.pushSettings()?.publicKey;
    if (!publicKey || !this.pwa.supported) return;
    await this.run(async () => {
      try {
        if (this.pushSubscribed()) await this.pwa.unsubscribe();
        else await this.pwa.subscribe(publicKey);
      } finally {
        this.pushSubscribed.set(await this.pwa.isSubscribed());
      }
    });
  }

  async saveTrustedHistory() {
    const profile = this.profile();
    if (!profile) return;
    await this.run(async () => {
      const saved = await this.api.patch<Profile>('/users/me', {
        displayName: profile.displayName, fullName: profile.fullName, discoverable: profile.discoverable,
        requireTrustedHistory: profile.requireTrustedHistory,
      });
      if (saved) this.profile.set(saved);
      this.realtime.reconnect();
      this.feedback.set('Chat access settings saved.');
    });
  }

  async enrollDevice() {
    await this.run(async () => {
      await this.api.post('/devices/enroll', { label: this.deviceLabel.trim() });
      this.deviceLabel = '';
      await this.loadDevices();
      this.realtime.reconnect();
      this.feedback.set('Device enrolled.');
    });
  }

  async removeDevice(device: Device) {
    await this.run(async () => {
      await this.api.delete('/devices/' + device.id);
      await this.loadDevices();
    });
  }

  async revokeSession(active: ActiveSession) {
    if (active.isCurrent) return;
    await this.run(async () => {
      await this.api.delete('/sessions/' + active.id);
      await this.loadDevices();
    });
  }

  async startTransfer() {
    await this.run(async () => this.transfer.set(await this.api.post<Transfer>('/devices/transfer', { durationMinutes: 15 })));
  }

  async copyDeviceLink() {
    await this.run(async () => {
      await navigator.clipboard.writeText(this.deviceLink());
      this.feedback.set('Link copied. Open it on your other device.');
    });
  }

  async recoverDevice() {
    await this.run(async () => {
      await this.api.post('/devices/recover', { token: this.recoveryCode.trim() });
      this.recoveryCode = '';
      await this.loadDevices();
      this.realtime.reconnect();
      this.feedback.set('History access restored on this device.');
    });
  }

  async markRead(notification: Notification) {
    await this.run(async () => {
      await this.api.post('/notifications/' + notification.id + '/read');
      await Promise.all([this.loadNotifications(), this.realtime.refreshUnreadNotifications()]);
    });
  }

  async acceptGroup(invite: GroupInvite, accept: boolean) {
    await this.run(async () => {
      await this.api.post('/groups/invitations/' + invite.id, { accept });
      await this.loadNotifications();
      if (accept) await this.router.navigate(['/app/chats', invite.conversationId]);
    });
  }

  async feedbackSupport() {
    await this.run(async () => {
      await this.api.post('/support', { details: this.supportText.trim() });
      this.supportText = '';
      this.feedback.set('Feedback sent.');
    });
  }

  readable(kind: string) {
    return kind.replace(/([a-z])([A-Z])/g, '$1 $2').replace(/[-_]/g, ' ').replace(/^./, first => first.toUpperCase());
  }

  private setContactFields(profile: Profile) {
    this.contactEmail = profile.contactEmail ?? profile.email ?? '';
    this.contactPhone = profile.contactPhone ?? '';
  }

  private async loadFriends() {
    this.friends.set(await this.api.get<Friends>('/friends'));
  }

  private async loadDevices() {
    const [devices, sessions, alerts] = await Promise.all([
      this.api.get<Device[]>('/devices'), this.api.get<ActiveSession[]>('/sessions'), this.api.get<SecurityEvent[]>('/devices/alerts'),
    ]);
    this.devices.set(devices);
    this.sessions.set(sessions);
    this.alerts.set(alerts);
  }

  private async loadNotifications() {
    const [notifications, groupInvites] = await Promise.all([
      this.api.get<Notification[]>('/notifications'), this.api.get<GroupInvite[]>('/groups/invitations'),
    ]);
    this.notifications.set(notifications);
    this.groupInvites.set(groupInvites);
  }

  private async run(task: () => Promise<void>) {
    if (this.actionPending()) return;
    this.problem.set('');
    this.feedback.set('');
    this.actionPending.set(true);
    try { await task(); }
    catch (error) { this.problem.set(errorMessage(error)); }
    finally { this.actionPending.set(false); }
  }
}
