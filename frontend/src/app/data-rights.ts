import { DatePipe } from '@angular/common';
import { Component, computed, DestroyRef, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Api, errorMessage, query } from './core';

export type ErasureStatus = 'pending' | 'held' | 'fulfilled' | 'declined' | 'cancelled';

export interface ErasureRequest {
  id: string;
  status: ErasureStatus;
  createdAt: string;
  updatedAt: string;
}

export const erasureLabels: Record<ErasureStatus, string> = {
  pending: 'Pending review', held: 'Held for review', fulfilled: 'Fulfilled',
  declined: 'Declined', cancelled: 'Cancelled',
};

interface AccountExport {
  generatedAt: string;
  messages: unknown[];
  nextCursor: string | null;
}

export function saveAccountData(data: AccountExport, page: number): void {
  const name = 'fcm-account-data-' + data.generatedAt.slice(0, 10) + '-' + String(page).padStart(3, '0') + '.json';
  const blob = new Blob([JSON.stringify(data, null, 2) + '\n'], { type: 'application/json' });
  const url = URL.createObjectURL(blob);
  const release = URL.revokeObjectURL.bind(URL);
  const download = document.createElement('a');
  download.href = url;
  download.download = name;
  document.body.append(download);
  try { download.click(); }
  finally {
    download.remove();
    setTimeout(() => release(url), 1000);
  }
}

@Component({
  selector: 'fcm-data-rights',
  imports: [DatePipe, FormsModule],
  templateUrl: './data-rights.html',
})
export class DataRights {
  private readonly api = inject(Api);
  private readonly destroyed = inject(DestroyRef);
  readonly requests = signal<ErasureRequest[] | null>(null);
  readonly busyExport = signal(false);
  readonly busyRequest = signal(false);
  readonly exportCursor = signal<string | null>(null);
  readonly exportPage = signal(0);
  readonly exportProblem = signal('');
  readonly exportFeedback = signal('');
  readonly requestProblem = signal('');
  readonly requestFeedback = signal('');
  readonly confirming = signal(false);
  readonly labels = erasureLabels;
  readonly hasOpenRequest = computed(() => this.requests()?.some(item => item.status === 'pending' || item.status === 'held') ?? false);
  confirmation = '';

  constructor() { void this.loadRequests(); }

  async exportData(more = false) {
    const before = more ? this.exportCursor() : null;
    if (this.busyExport() || (more && !before)) return;
    const page = more ? this.exportPage() + 1 : 1;
    this.busyExport.set(true);
    this.exportProblem.set('');
    this.exportFeedback.set('');
    try {
      const data = await this.api.get<AccountExport>('/privacy/export' + query({ before }));
      if (this.destroyed.destroyed) return;
      saveAccountData(data, page);
      this.exportPage.set(page);
      this.exportCursor.set(data.nextCursor);
      this.exportFeedback.set(data.nextCursor
        ? 'Export page ' + page + ' is ready. More messages are available.'
        : 'Export page ' + page + ' is ready. This is the last page.');
    } catch (error) {
      this.exportProblem.set(errorMessage(error, 'The account export could not be made.'));
    } finally { this.busyExport.set(false); }
  }

  async loadRequests() {
    this.requestProblem.set('');
    try {
      this.requests.set(await this.api.get<ErasureRequest[]>('/privacy/erasure-requests'));
    } catch (error) {
      this.requestProblem.set(errorMessage(error, 'Erasure requests could not be loaded.'));
    }
  }

  async requestErasure() {
    if (this.confirmation !== 'ERASE' || this.busyRequest()) return;
    await this.runRequest(async () => {
      const result = await this.api.post<ErasureRequest>('/privacy/erasure-requests', { confirmation: this.confirmation });
      this.requests.update(items => [result, ...(items ?? []).filter(item => item.id !== result.id)]);
      this.closeConfirmation();
      this.requestFeedback.set('Erasure request submitted for review.');
    });
  }

  async cancelRequest(item: ErasureRequest) {
    if (item.status !== 'pending' || this.busyRequest()) return;
    await this.runRequest(async () => {
      await this.api.delete('/privacy/erasure-requests/' + item.id);
      this.requests.update(items => items && items.map(request => request.id === item.id
        ? { ...request, status: 'cancelled' } : request));
      this.requestFeedback.set('Erasure request cancelled.');
      await this.loadRequests();
    });
  }

  closeConfirmation() {
    this.confirmation = '';
    this.confirming.set(false);
  }

  private async runRequest(action: () => Promise<void>) {
    this.busyRequest.set(true);
    this.requestProblem.set('');
    this.requestFeedback.set('');
    try { await action(); }
    catch (error) { this.requestProblem.set(errorMessage(error, 'The erasure request could not be updated.')); }
    finally { this.busyRequest.set(false); }
  }
}
