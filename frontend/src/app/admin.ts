import { DatePipe, DecimalPipe } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, effect, inject, signal, untracked } from '@angular/core';
import { FormsModule, NgForm } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Activity, ClipboardList, Gamepad2, LockKeyhole, LucideAngularModule, MessageCircle, ShieldCheck, Users } from 'lucide-angular';
import { Api, errorMessage, query, SessionStore, SignInLocation } from './core';
import { Realtime } from './realtime';
import { PushHealth } from './push-diagnostics';

interface AdminOverview {
  users: number; pending: number; conversations: number; messageCount: number; openReports: number; activeToday: number;
  presence?: { active: number; idle: number; background: number };
}
interface ObservedDay { day: string; activeSeconds: number; connectedSeconds: number; accounts?: number }
interface AdminUser {
  id: string; username: string; displayName: string; status: string; emailVerifiedAt?: string | null; contactSubmittedAt?: string | null;
  registeredName?: string;
  createdAt?: string; suspendedUntil?: string | null;
  requiresVerifiedEmail?: boolean;
}
interface ContactReview {
  fullName: string | null; email: string | null; phone: string | null; submittedAt: string | null; reviewVersion: string;
}
interface UserPage { items: AdminUser[]; nextCursor: string | null }
interface AdminAccount {
  id: string; username: string; status: 'approved' | 'suspended'; createdAt: string;
  maySuspend: boolean; mayRevokeSessions: boolean; mayGrantCoins?: boolean; mayRecoverPasswords?: boolean;
}
interface AdminPage { items: AdminAccount[]; nextCursor: string | null }
interface Support { id: string; kind: string; status: string; createdAt: string; subjectId?: string; reporterId?: string; details?: string }
interface GamesOverview { openRooms: number; createdIn24Hours: number; completedIn24Hours: number; openByGame: Record<string, number> }
interface AdminAnalytics {
  devices: { browser: string; operatingSystem: string; count: number }[];
  registeredDevices?: { browser: string; operatingSystem: string; count: number }[];
  publicAreas: { page: string; count: number; seconds: number }[];
  registered: number;
  verified: number;
  approved?: number;
  pending?: number;
  optionalAnalyticsAccounts: number;
  activeAccountsToday: number;
  observedPresence?: ObservedDay[];
}
interface RoomAdmin { id: string; gameId: string; status: string; playerCount: number; updatedAt: string }
interface ReviewMessage { id: string; senderName: string; body: string | null; createdAt: string; deletedAt: string | null }
interface ReviewPage { items: ReviewMessage[]; nextCursor: string | null }
interface InvestigationItem {
  id: string; kind?: string; title?: string; status?: string; createdAt?: string; updatedAt?: string;
  lastMessageAt?: string; deviceLabel?: string; expiresAt?: string; lastSeenAt?: string;
  location?: (SignInLocation & { observedAt?: string | null }) | null;
  endedAt?: string; revokedAt?: string; endReason?: string; reason?: string; actorId?: string; nickname?: string; amount?: number;
  sessionSeconds?: number;
  actorName?: string | null; contextName?: string | null; accountName?: string | null;
}
interface Investigation {
  user: AdminUser; tab: string; items: InvestigationItem[];
  profile?: { fullName: string | null; email: string | null; phone: string | null; lastSignIn: string | null };
  observedPresence?: ObservedDay[];
}
interface HealthMetric {
  area: string; count: number; clientErrors: number; serverErrors: number; recentSamples: number;
  p50Milliseconds: number | null; p95Milliseconds: number | null;
}
interface Health {
  database: string; pendingDeliveryEvents: number; mostRecentMaintenance: string | null;
  databaseBytes?: number | null; storageBudgetBytes?: number | null; pendingPush?: number | null;
  attachments?: { enabled: boolean; storedBytes: number | null; reservedBytes: number | null; limitBytes: number; capacityWarning: boolean };
  api?: HealthMetric[]; delivery?: HealthMetric[];
}
interface AuditPage { integrity: boolean | string; items: Record<string, unknown>[]; nextCursor: string | null }

const headings: Record<string, [string, string]> = {
  overview: ['Operations overview', 'Account verification, service activity, and game health.'],
  users: ['User management', 'Review verification and account status.'],
  support: ['Reports & support', 'Review reports and support requests.'],
  health: ['System health', 'Check whether the API is responding.'],
  profile: ['Admin profile', 'Review your permissions and manage your password.'],
  elevate: ['Elevate access', 'Use your separate Super Admin credential and authenticator code.'],
  investigation: ['User investigation', 'Sensitive views are recorded in the audit log.'],
  audit: ['Audit log', 'Review audited administration and security activity.'],
  games: ['Game rooms', 'Monitor active game rooms and moderation controls.'],
  admins: ['Admin accounts', 'Provision Normal Admin accounts and manage their permissions.'],
};

const investigationTabs = [
  { id: 'overview', name: 'Overview' }, { id: 'sessions', name: 'Logins & sessions' },
  { id: 'direct', name: 'Chats' }, { id: 'groups', name: 'Groups' }, { id: 'games', name: 'Games' },
  { id: 'rewards', name: 'Rewards' }, { id: 'devices', name: 'Devices' }, { id: 'reports', name: 'Reports' },
  { id: 'activity', name: 'Activity timeline' }, { id: 'location', name: 'Location' },
  { id: 'security', name: 'Security' }, { id: 'audit', name: 'Audit' },
];
const statusOptions = [
  { id: 'rejected', name: 'Reject' },
  { id: 'reverification', name: 'Request reverification' }, { id: 'suspended', name: 'Suspend' },
  { id: 'pending', name: 'Return to review' },
  { id: 'archived', name: 'Remove account (archive)' }, { id: 'restore', name: 'Restore to pending review' },
];
const accountFilters = [
  { id: '', label: 'All accounts' }, { id: 'active', label: 'Active' }, { id: 'pending', label: 'Pending' },
  { id: 'suspended', label: 'Suspended' }, { id: 'rejected', label: 'Rejected' }, { id: 'archived', label: 'Archived & erased' },
];
const safeDetailKeys = [
  'id', 'userId', 'sessionId', 'username', 'displayName', 'kind', 'status', 'createdAt', 'occurredAt', 'expiresAt',
  'revokedAt', 'lastSeenAt', 'label', 'role', 'mode', 'verifiedAt', 'emailVerifiedAt', 'action', 'reason',
  'updatedAt', 'memberCount', 'gameId', 'nickname', 'result', 'actorName', 'actorId', 'resourceId', 'targetId', 'sequence',
  'previousHash', 'hash', 'conversationId',
];

@Component({
  selector: 'fcm-admin',
  imports: [DatePipe, DecimalPipe, FormsModule, RouterLink, LucideAngularModule, PushHealth],
  templateUrl: './admin.html',
  styleUrl: './admin.css',
})
export class Admin {
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly realtime = inject(Realtime);
  private readonly destroyed = inject(DestroyRef);
  readonly session = inject(SessionStore);
  readonly page = this.route.snapshot.data['page'] as string;
  readonly heading = headings[this.page];
  readonly icons = { Activity, ClipboardList, Gamepad2, LockKeyhole, MessageCircle, ShieldCheck, Users };
  readonly loading = signal(true);
  readonly busy = signal(false);
  readonly problem = signal('');
  readonly feedback = signal('');
  readonly passwordProblem = signal('');
  readonly overview = signal<AdminOverview | null>(null);
  readonly users = signal<AdminUser[]>([]);
  readonly adminAccounts = signal<AdminAccount[]>([]);
  readonly adminCursor = signal<string | null>(null);
  readonly provisioning = signal(false);
  readonly editingAdmin = signal<AdminAccount | null>(null);
  readonly userCursor = signal<string | null>(null);
  readonly auditCursor = signal<string | null>(null);
  readonly support = signal<Support[]>([]);
  readonly selectedReport = signal<Support | null>(null);
  readonly gameOverview = signal<GamesOverview | null>(null);
  readonly analytics = signal<AdminAnalytics | null>(null);
  readonly rooms = signal<RoomAdmin[]>([]);
  readonly health = signal<Health | null>(null);
  readonly audit = signal<Record<string, unknown>[]>([]);
  readonly auditIntegrity = signal<boolean | string | null>(null);
  readonly investigation = signal<Investigation | null>(null);
  readonly investigationTab = signal('overview');
  readonly reviewItems = signal<ReviewMessage[] | null>(null);
  readonly reviewCursor = signal<string | null>(null);
  readonly statusUser = signal<AdminUser | null>(null);
  readonly coinUser = signal<{ user: AdminUser; operationId: string } | null>(null);
  readonly coinAttempt = signal<{ amount: number; reason: string } | null>(null);
  readonly revokeUser = signal<AdminUser | null>(null);
  readonly contactReview = signal<{ user: AdminUser; details: ContactReview } | null>(null);
  readonly statuses = statusOptions;
  readonly accountFilters = accountFilters;
  readonly accountFilter = signal('');
  readonly tabs = investigationTabs;
  readonly elevationCodePattern = /^[0-9]{6}$/;
  readonly adminUserId = signal(this.route.snapshot.paramMap.get('id'));
  private investigationVersion = 0;
  private investigationRefresh?: ReturnType<typeof setTimeout>;
  username = '';
  password = '';
  mfaCode = '';
  readonly passwordChange = { currentPassword: '', newPassword: '', confirmPassword: '' };
  statusChoice = '';
  statusReason = '';
  revokeReason = '';
  approvalReason = '';
  suspendMinutes = 1440;
  searchName = '';
  reviewReason = '';
  reviewConversationId = '';
  adminUsername = '';
  adminPassword = '';
  adminActive = true;
  adminMaySuspend = false;
  adminMayRevoke = false;
  adminMayGrantCoins = false;
  adminMayRecoverPasswords = false;
  coinAmount: number | null = null;
  coinReason = '';

  constructor() {
    if (this.page === 'overview') {
      const refresh = setInterval(() => {
        if (document.visibilityState === 'visible')
          void this.api.get<AdminOverview>('/admin/overview')
            .then(value => this.overview.set(value), () => undefined);
      }, 20000);
      this.destroyed.onDestroy(() => clearInterval(refresh));
    }
    if (this.page === 'investigation') {
      const params = this.route.paramMap.subscribe(values => {
        const next = values.get('id');
        if (next === this.adminUserId()) return;
        this.adminUserId.set(next);
        this.investigation.set(null);
        this.statusUser.set(null);
        void this.openTab('overview');
      });
      this.destroyed.onDestroy(() => params.unsubscribe());
    }
    const sync = this.realtime.syncWith(async () => {
      if (this.page === 'investigation' && this.investigationTab() === 'activity') await this.loadInvestigation();
    });
    this.destroyed.onDestroy(sync);
    this.destroyed.onDestroy(() => clearTimeout(this.investigationRefresh));
    effect(onCleanup => {
      const id = this.adminUserId();
      if (this.page !== 'investigation' || !id || this.investigationTab() !== 'activity' || this.session.current()?.mode !== 'super') return;
      onCleanup(untracked(() => this.realtime.watch('Investigation', id)));
    });
    effect(() => {
      const event = this.realtime.event();
      const id = this.adminUserId();
      const subject = (event?.payload as { userId?: string } | null)?.userId;
      if (event?.name === 'ActivityChanged' && subject === id && this.page === 'investigation' && this.investigationTab() === 'activity') {
        clearTimeout(this.investigationRefresh);
        this.investigationRefresh = setTimeout(() => {
          if (this.investigationTab() === 'activity' && this.adminUserId() === id) void this.loadInvestigation().catch(() => undefined);
        }, 250);
      }
    });
    void this.load();
  }

  can(permission: string) {
    const active = this.session.current();
    return active?.mode === 'super' || !!active?.permissions.includes(permission);
  }

  canApprove(user: AdminUser) {
    const eligible = user.requiresVerifiedEmail ? user.emailVerifiedAt : user.contactSubmittedAt || user.emailVerifiedAt;
    return user.status !== 'approved' && user.status !== 'archived' && !!eligible &&
      this.can('verification.manage') && this.canChangeStatus(user);
  }

  canChangeStatus(user: AdminUser) {
    return user.status !== 'erased' && (this.can('users.suspend') ||
      user.status !== 'suspended' && user.status !== 'archived' && this.can('verification.manage'));
  }

  canGrantCoins(user: AdminUser) {
    return this.can('wallet.grant') && (user.status === 'approved' || user.status === 'pending' && !user.requiresVerifiedEmail);
  }

  openCoinGrant(user: AdminUser) {
    if (!this.canGrantCoins(user)) return;
    this.coinAmount = null;
    this.coinReason = '';
    this.coinAttempt.set(null);
    this.coinUser.set({ user, operationId: crypto.randomUUID() });
  }

  async grantCoins() {
    const target = this.coinUser();
    const amount = this.coinAmount;
    const reason = this.coinReason.trim();
    if (!target || !this.canGrantCoins(target.user) || amount === null || !Number.isInteger(amount) ||
        amount < 1 || amount > 1_000_000 || !reason) return;
    const input = this.coinAttempt() ?? { amount, reason };
    await this.run(async () => {
      this.coinAttempt.set(input);
      const result = await this.api.post<{ balance: number }>('/admin/users/' + target.user.id + '/coins', {
        ...input, operationId: target.operationId,
      });
      this.coinUser.set(null);
      this.feedback.set('Coins added. Balance ' + result.balance.toLocaleString() + '.');
    });
  }

  canChooseStatus(user: AdminUser, status: string) {
    if (user.status === 'archived') return status === 'restore' && this.can('users.suspend');
    if (status === 'restore') return false;
    if (status === 'archived') return this.can('users.suspend');
    if (status === 'suspended') return this.can('users.suspend');
    if (!this.can('verification.manage')) return false;
    if (status === 'pending') return user.status === 'rejected' || user.status === 'reverification';
    return status !== 'reverification' || !!user.requiresVerifiedEmail && !!user.emailVerifiedAt;
  }

  async load() {
    this.loading.set(true);
    this.problem.set('');
    this.contactReview.set(null);
    try {
      switch (this.page) {
        case 'overview': {
          const [overview, games, analytics] = await Promise.all([
            this.api.get<AdminOverview>('/admin/overview'),
            this.api.get<GamesOverview>('/admin/games/overview'),
            this.api.get<AdminAnalytics>('/admin/analytics').catch(() => null),
          ]);
          this.overview.set(overview);
          this.gameOverview.set(games);
          this.analytics.set(analytics);
          break;
        }
        case 'users': await this.loadUsers(); break;
        case 'admins': await this.loadAdminAccounts(); break;
        case 'support': this.support.set(await this.api.get<Support[]>('/admin/support')); break;
        case 'health': this.health.set(await this.api.get<Health>('/admin/health')); break;
        case 'audit': await this.loadAudit(); break;
        case 'investigation': await this.loadInvestigation(); break;
        case 'games': await this.loadGames(); break;
      }
    } catch (error) { this.problem.set(errorMessage(error)); }
    finally { this.loading.set(false); }
  }

  async elevate() {
    await this.run(async () => {
      const code = this.mfaCode.trim();
      if (!this.elevationCodePattern.test(code)) {
        this.problem.set('Enter exactly six digits from your authenticator app.');
        return;
      }
      try {
        await this.session.elevate(this.username.trim(), this.password, code);
        await this.router.navigateByUrl('/super-admin', { replaceUrl: true });
      } catch (error) {
        if (!(error instanceof HttpErrorResponse) || error.status !== 401) throw error;
        const active = await this.session.refresh();
        if (active?.mode === 'admin') {
          this.problem.set('Check your Super Admin password and try a fresh code from the authenticator entry for this site.');
        }
      } finally { this.password = this.mfaCode = ''; }
    });
  }

  async exit() {
    await this.run(async () => {
      await this.session.exitElevation();
      await this.router.navigateByUrl('/admin', { replaceUrl: true });
    });
  }

  async changePassword(form: NgForm) {
    if (this.busy()) return;
    this.passwordProblem.set('');
    const { currentPassword, newPassword, confirmPassword } = this.passwordChange;
    if (form.invalid || newPassword !== confirmPassword) return;
    this.busy.set(true);
    try {
      await this.session.changeAdminPassword(currentPassword, newPassword);
    } catch (error) {
      this.passwordProblem.set(errorMessage(error, 'Could not change your password. Try again.'));
    } finally {
      this.passwordChange.currentPassword = this.passwordChange.newPassword = this.passwordChange.confirmPassword = '';
      form.resetForm(this.passwordChange);
      this.busy.set(false);
    }
  }

  async reviewStatus() {
    const user = this.statusUser();
    const status = this.statusChoice;
    if (!user || !status) return;
    await this.run(async () => {
      await this.api.patch('/admin/users/' + user.id, {
        status, reason: this.statusReason.trim() || null, suspendMinutes: status === 'suspended' ? this.suspendMinutes : null,
      });
      this.statusUser.set(null);
      this.statusChoice = this.statusReason = '';
      if (this.page === 'investigation') await this.loadInvestigation();
      else await this.loadUsers();
      this.feedback.set(status === 'approved' ? 'Account approved.' : status === 'restore'
        ? 'Account restored to pending review.' : status === 'archived' ? 'Account archived.' : 'Account status updated.');
    });
  }

  chooseStatus(user: AdminUser) {
    this.contactReview.set(null);
    this.revokeUser.set(null);
    this.statusUser.set(user);
    this.statusChoice = this.statusReason = '';
  }

  async openApproval(user: AdminUser) {
    if (!this.canApprove(user)) return;
    if (!user.contactSubmittedAt) {
      this.chooseStatus(user);
      this.statusChoice = 'approved';
      return;
    }
    await this.run(async () => {
      this.statusUser.set(null);
      this.contactReview.set(null);
      this.approvalReason = '';
      const details = await this.api.get<ContactReview>(`/admin/users/${user.id}/contact-review`);
      this.contactReview.set({ user, details });
    });
  }

  async approveContactReview() {
    const review = this.contactReview();
    if (!review?.details.email || !review.details.phone || !review.details.submittedAt) return;
    const reason = this.approvalReason.trim();
    if (review.user.requiresVerifiedEmail && !reason) return;
    await this.run(async () => {
      try {
        await this.api.patch(`/admin/users/${review.user.id}`, { status: 'approved', reviewVersion: review.details.reviewVersion,
          ...(reason ? { reason } : {}) });
      } catch (error) {
        if (!(error instanceof HttpErrorResponse) || error.status !== 409) throw error;
        this.contactReview.set(null);
        this.problem.set(errorMessage(error, 'Contact details changed. Open the review again.'));
        return;
      }
      this.contactReview.set(null);
      if (this.page === 'investigation') await this.loadInvestigation();
      else await this.loadUsers();
      this.feedback.set('Account approved.');
    });
  }

  chooseRevoke(user: AdminUser) {
    this.statusUser.set(null);
    this.contactReview.set(null);
    this.revokeReason = '';
    this.revokeUser.set(user);
  }

  async revoke() {
    const user = this.revokeUser();
    if (!user) return;
    await this.run(async () => {
      await this.api.post('/admin/users/' + user.id + '/revoke-sessions', { reason: this.revokeReason.trim() || null });
      this.revokeUser.set(null);
      this.revokeReason = '';
      this.feedback.set('User sessions revoked.');
    });
  }

  async selectAccountFilter(status: string) {
    this.accountFilter.set(status);
    await this.search();
  }

  async search(more = false) {
    await this.run(async () => {
      if (!more) this.contactReview.set(null);
      await this.loadUsers(more ? this.userCursor() : null);
    });
  }

  async downloadDirectory() {
    if (this.session.current()?.mode !== 'super' || !this.can('verification.manage')) return;
    await this.run(async () => {
      let file: Blob;
      try {
        file = await this.api.postFile('/super-admin/users/export', {
          q: this.searchName.trim() || null, status: this.accountFilter() || null,
        });
      } catch (error) {
        if (!(error instanceof HttpErrorResponse) || error.status !== 409) throw error;
        this.problem.set('Narrow the filters to 500 matching accounts or fewer.');
        return;
      }
      const url = URL.createObjectURL(file);
      const link = document.createElement('a');
      link.href = url;
      link.download = 'fcm-accounts-' + new Date().toISOString().slice(0, 10) + '.csv';
      link.click();
      setTimeout(() => URL.revokeObjectURL(url), 1000);
      this.feedback.set('Account directory downloaded.');
    });
  }
  async moreAdmins() { await this.run(() => this.loadAdminAccounts(this.adminCursor())); }
  openAdminForm(account: AdminAccount | null = null) {
    this.editingAdmin.set(account);
    this.provisioning.set(!account);
    this.adminUsername = account?.username ?? '';
    this.adminPassword = '';
    this.adminActive = account?.status !== 'suspended';
    this.adminMaySuspend = account?.maySuspend ?? false;
    this.adminMayRevoke = account?.mayRevokeSessions ?? false;
    this.adminMayGrantCoins = account?.mayGrantCoins ?? false;
    this.adminMayRecoverPasswords = account?.mayRecoverPasswords ?? false;
  }

  closeAdminForm() {
    this.editingAdmin.set(null);
    this.provisioning.set(false);
    this.adminPassword = '';
  }

  async saveAdmin() {
    const account = this.editingAdmin();
    const grants = {
      maySuspend: this.adminMaySuspend, mayRevokeSessions: this.adminMayRevoke, mayGrantCoins: this.adminMayGrantCoins,
      mayRecoverPasswords: this.adminMayRecoverPasswords,
    };
    await this.run(async () => {
      try {
        if (account) {
          const updated = await this.api.patch<AdminAccount>('/super-admin/admins/' + account.id, {
            ...grants, active: this.adminActive, password: this.adminPassword || undefined,
          });
          this.adminAccounts.update(items => items.map(item => item.id === updated.id ? updated : item));
          this.feedback.set('Admin account updated.');
        } else {
          const created = await this.api.post<AdminAccount>('/super-admin/admins', {
            ...grants, username: this.adminUsername.trim(), password: this.adminPassword,
          });
          this.adminAccounts.update(items => [created, ...items]);
          this.feedback.set('Admin account created.');
        }
        this.closeAdminForm();
      } finally { this.adminPassword = ''; }
    });
  }
  async moreAudit() { await this.run(() => this.loadAudit(this.auditCursor())); }
  async openReport(id: string) {
    await this.run(async () => this.selectedReport.set(await this.api.get<Support>('/super-admin/support/' + id)));
  }
  async resolveReport(status: 'open' | 'resolved') {
    const report = this.selectedReport();
    if (!report) return;
    await this.run(async () => {
      await this.api.patch('/super-admin/support/' + report.id, { status });
      this.selectedReport.set(null);
      this.support.set(await this.api.get<Support[]>('/admin/support'));
    });
  }
  async openTab(tab: string) {
    this.investigationTab.set(tab);
    this.reviewItems.set(null);
    this.reviewCursor.set(null);
    this.reviewConversationId = this.reviewReason = '';
    this.loading.set(true);
    try { await this.loadInvestigation(); }
    catch (error) { this.problem.set(errorMessage(error)); }
    finally { this.loading.set(false); }
  }

  async inspectChat(before?: string | null) {
    const conversationId = this.reviewConversationId;
    const reason = this.reviewReason.trim();
    if (!conversationId || reason.length < 12) return;
    await this.run(async () => {
      const review = await this.api.post<ReviewPage>('/super-admin/conversations/' + conversationId + '/review', { reason, before: before || null });
      this.reviewItems.update(items => before ? [...(items ?? []), ...review.items] : review.items);
      this.reviewCursor.set(review.nextCursor);
    });
  }

  async endRoom(room: RoomAdmin) {
    await this.run(async () => {
      await this.api.post('/super-admin/games/rooms/' + room.id + '/end');
      await this.loadGames();
      this.feedback.set('Room ended.');
    });
  }

  fields(record: Record<string, unknown>) {
    return safeDetailKeys.filter(key => typeof record[key] === 'string' || typeof record[key] === 'number')
      .map(key => ({ key: this.readable(key), value: record[key] }));
  }

  readable(value: string) {
    return value.replace(/([a-z])([A-Z])/g, '$1 $2').replace(/[-_.]/g, ' ').replace(/^./, first => first.toUpperCase());
  }

  mebibytes(bytes: number) {
    return (bytes / (1024 * 1024)).toLocaleString(undefined, { maximumFractionDigits: 1 }) + ' MiB';
  }

  observedDuration(seconds: number) {
    const minutes = Math.floor(seconds / 60);
    if (!minutes) return seconds + ' s';
    if (minutes < 60) return minutes + ' min';
    return Math.floor(minutes / 60) + ' h ' + minutes % 60 + ' min';
  }

  private async loadUsers(after?: string | null) {
    const page = await this.api.get<UserPage>('/admin/users' + query({ after, q: this.searchName.trim(), status: this.accountFilter() }));
    this.users.update(previous => after ? [...previous, ...page.items] : page.items);
    this.userCursor.set(page.nextCursor);
  }

  private async loadAdminAccounts(after?: string | null) {
    const page = await this.api.get<AdminPage>('/super-admin/admins' + query({ after }));
    this.adminAccounts.update(previous => {
      if (!after) return page.items;
      const existing = new Set(previous.map(item => item.id));
      return [...previous, ...page.items.filter(item => !existing.has(item.id))];
    });
    this.adminCursor.set(page.nextCursor);
  }

  private async loadInvestigation() {
    const id = this.adminUserId();
    if (!id) return;
    const sequence = ++this.investigationVersion;
    const result = await this.api.get<Investigation>('/super-admin/users/' + id + '/investigation' + query({ tab: this.investigationTab() }));
    if (sequence === this.investigationVersion) this.investigation.set(result);
  }

  private async loadAudit(after?: string | null) {
    const result = await this.api.get<AuditPage>('/super-admin/audit' + query({ before: after }));
    this.audit.update(previous => after ? [...previous, ...result.items] : result.items);
    this.auditCursor.set(result.nextCursor);
    this.auditIntegrity.set(result.integrity);
  }

  private async loadGames() {
    this.gameOverview.set(await this.api.get<GamesOverview>('/admin/games/overview'));
    if (this.session.current()?.mode === 'super') {
      this.rooms.set(await this.api.get<RoomAdmin[]>('/super-admin/games/rooms'));
    }
  }

  private async run(action: () => Promise<void>) {
    if (this.busy()) return;
    this.busy.set(true);
    this.problem.set('');
    this.feedback.set('');
    try { await action(); }
    catch (error) { this.problem.set(errorMessage(error)); }
    finally { this.busy.set(false); }
  }
}
