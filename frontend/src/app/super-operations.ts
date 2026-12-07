import { DatePipe } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Api, errorMessage, query } from './core';

interface Group {
  id: string;
  title: string;
  memberCount: number;
  createdAt: string;
  archived: boolean;
  retentionHours: number | null;
}
interface GroupRow extends Omit<Group, 'archived'> { archivedAt: string | null }
type Role = 'owner' | 'admin' | 'moderator' | 'member';
interface GroupMember {
  user: { id: string; username: string; displayName: string };
  role: Role;
  joinedAt: string;
}
type GroupAction = 'archive' | 'restore' | 'retention';
type MemberAction = Role | 'remove';

@Component({
  selector: 'fcm-group-moderation',
  imports: [DatePipe, FormsModule],
  templateUrl: './group-moderation.html',
})
export class GroupModeration {
  private readonly api = inject(Api);
  private memberQuery = 0;
  readonly groups = signal<Group[]>([]);
  readonly members = signal<GroupMember[]>([]);
  readonly current = signal<Group | null>(null);
  readonly selectedMember = signal<GroupMember | null>(null);
  readonly cursor = signal<string | null>(null);
  readonly loading = signal(false);
  readonly loadingMembers = signal(false);
  readonly busy = signal(false);
  readonly problem = signal('');
  readonly feedback = signal('');
  readonly roles: Role[] = ['owner', 'admin', 'moderator', 'member'];
  groupAction: GroupAction | '' = '';
  memberAction: MemberAction | '' = '';
  retention: number | null = null;
  temporary = false;
  reason = '';
  memberReason = '';

  constructor() { void this.load(); }

  async load(more = false) {
    if (this.loading() || (more && !this.cursor())) return;
    this.loading.set(true);
    this.problem.set('');
    try {
      const result = await this.api.get<{ items: GroupRow[]; nextCursor: string | null }>(
        '/super-admin/groups' + query({ before: more ? this.cursor() : null }),
      );
      const updated = result.items.map(({ archivedAt, ...group }) => ({ ...group, archived: !!archivedAt }));
      this.groups.update(groups => more ? [...groups, ...updated] : updated);
      this.cursor.set(result.nextCursor);
    } catch (error) { this.problem.set(errorMessage(error, 'The group directory could not be loaded.')); }
    finally { this.loading.set(false); }
  }

  async open(group: Group) {
    this.current.set(group);
    this.resetDecision();
    this.problem.set('');
    this.feedback.set('');
    this.selectedMember.set(null);
    this.members.set([]);
    try { await this.loadMembers(group.id); }
    catch (error) { this.problem.set(errorMessage(error, 'Group members could not be loaded.')); }
  }

  close() {
    this.current.set(null);
    this.selectedMember.set(null);
    this.members.set([]);
    this.resetDecision();
  }

  openMember(member: GroupMember) {
    this.selectedMember.set(member);
    this.memberAction = this.memberReason = '';
    this.problem.set('');
    this.feedback.set('');
  }

  async decideGroup() {
    const group = this.current();
    const action = this.groupAction;
    if (!group || !action || !this.validReason(this.reason)) return;
    const value = action === 'retention' && this.temporary ? this.retention : null;
    if (action === 'retention' && this.temporary && !this.validHours(value)) return;
    await this.run(async () => {
      await this.api.post('/super-admin/groups/' + group.id + '/decision', {
        action, reason: this.reason.trim(), retentionHours: action === 'retention' ? value : undefined,
      });
      const updated = {
        ...group, retentionHours: action === 'retention' ? value : group.retentionHours,
        archived: action === 'archive' || (action !== 'restore' && group.archived),
      };
      this.current.set(updated);
      this.groups.update(items => items.map(item => item.id === group.id ? updated : item));
      this.resetDecision();
      this.feedback.set('Group decision recorded.');
    });
  }

  async decideMember() {
    const group = this.current();
    const member = this.selectedMember();
    const action = this.memberAction;
    if (!group || !member || !action || !this.validReason(this.memberReason)) return;
    await this.run(async () => {
      await this.api.patch('/super-admin/groups/' + group.id + '/members/' + member.user.id, {
        action, reason: this.memberReason.trim(),
      });
      this.selectedMember.set(null);
      this.feedback.set('Membership decision recorded.');
      await this.loadMembers(group.id);
      const updated = {
        ...group, memberCount: this.members().length,
        archived: group.archived || !this.members().length,
      };
      this.current.set(updated);
      this.groups.update(items => items.map(item => item.id === group.id ? updated : item));
    });
  }

  validReason(value: string) { const length = value.trim().length; return length >= 12 && length <= 500; }

  validHours(hours: number | null) { return hours !== null && Number.isInteger(hours) && hours >= 1 && hours <= 168; }

  private resetDecision() {
    this.groupAction = this.reason = '';
    this.retention = this.current()?.retentionHours ?? null;
    this.temporary = this.retention !== null;
  }

  private async loadMembers(id: string) {
    const version = ++this.memberQuery;
    this.loadingMembers.set(true);
    try {
      const members = await this.api.get<GroupMember[]>('/super-admin/groups/' + id + '/members');
      if (version === this.memberQuery && this.current()?.id === id) this.members.set(members);
    } finally {
      if (version === this.memberQuery) this.loadingMembers.set(false);
    }
  }

  private async run(action: () => Promise<void>) {
    if (this.busy()) return;
    this.busy.set(true);
    this.feedback.set('');
    this.problem.set('');
    try { await action(); }
    catch (error) { this.problem.set(errorMessage(error, 'The moderation decision could not be recorded.')); }
    finally { this.busy.set(false); }
  }
}

interface SettingsView {
  defaultGroupRetentionHours: number | null;
  guestAnalyticsEnabled: boolean;
  chatUploadsPaused: boolean;
  chatUploadStorageConfigured: boolean;
  updatedAt: string | null;
}

@Component({
  selector: 'fcm-platform-settings',
  imports: [DatePipe, FormsModule],
  templateUrl: './platform-settings.html',
})
export class PlatformSettings {
  private readonly api = inject(Api);
  readonly settings = signal<SettingsView | null>(null);
  readonly loading = signal(false);
  readonly busy = signal(false);
  readonly feedback = signal('');
  readonly problem = signal('');
  temporary = false;
  retention: number | null = null;
  guestAnalytics = false;
  chatUploadsPaused = false;
  reason = '';

  constructor() { void this.load(); }

  async load() {
    if (this.loading()) return;
    this.loading.set(true);
    this.problem.set('');
    try { this.apply(await this.api.get<SettingsView>('/super-admin/settings')); }
    catch (error) { this.problem.set(errorMessage(error, 'Platform settings could not be loaded.')); }
    finally { this.loading.set(false); }
  }

  async save() {
    if (this.busy() || !this.valid()) return;
    this.busy.set(true);
    this.problem.set('');
    this.feedback.set('');
    try {
      const saved = await this.api.put<SettingsView>('/super-admin/settings', {
        defaultGroupRetentionHours: this.temporary ? this.retention : null,
        guestAnalyticsEnabled: this.guestAnalytics,
        chatUploadsPaused: this.chatUploadsPaused,
        reason: this.reason.trim(),
      });
      this.apply(saved);
      this.reason = '';
      this.feedback.set('Platform settings saved. The change was audited.');
    } catch (error) { this.problem.set(errorMessage(error, 'Platform settings could not be saved.')); }
    finally { this.busy.set(false); }
  }

  valid() {
    const length = this.reason.trim().length;
    const hours = this.retention;
    return length >= 12 && length <= 500
      && (!this.temporary || (hours !== null && Number.isInteger(hours) && hours >= 1 && hours <= 168));
  }

  private apply(settings: SettingsView) {
    this.settings.set(settings);
    this.retention = settings.defaultGroupRetentionHours;
    this.temporary = this.retention !== null;
    this.guestAnalytics = settings.guestAnalyticsEnabled;
    this.chatUploadsPaused = settings.chatUploadsPaused === true;
  }
}
