import { HttpErrorResponse } from '@angular/common/http';
import { inject, Injectable } from '@angular/core';
import { Api } from './core';

export type MediaKind = 'photo' | 'audio' | 'video';
export interface AttachmentQuote { version: string; coins: number }
export interface AttachmentLease { id: string; path: string; committed: boolean }
export const mediaLimits: Record<MediaKind, number> = { photo: 1_000_000, audio: 2_000_000, video: 10_000_000 };

export function attachmentPriceChanged(error: unknown) {
  return error instanceof HttpErrorResponse && error.status === 409 &&
    /price changed/i.test(error.error?.title ?? error.error?.detail ?? '');
}

@Injectable({ providedIn: 'root' })
export class ChatAttachments {
  private readonly api = inject(Api);

  capabilities() { return this.api.get<{ enabled: boolean; retentionHours: number }>('/chat/attachments'); }
  quote(kind: MediaKind) { return this.api.post<AttachmentQuote>('/wallet/quote', { feature: kind }); }

  async reserve(conversation: string, input: {
    kind: MediaKind; bytes: number; caption: string; operationId: string; quoteVersion: string;
  }): Promise<AttachmentLease> {
    const path = '/conversations/' + conversation + '/attachments';
    const result = await this.api.post<{ uploadId: string; committed: boolean }>(path, input);
    return { id: result.uploadId, path, committed: result.committed };
  }

  commit(lease: AttachmentLease, data: Blob) {
    return lease.committed ? Promise.resolve() : this.api.upload(lease.path + '/' + lease.id, data);
  }

  cancel(lease: AttachmentLease) {
    if (!lease.committed) void this.api.delete(lease.path + '/' + lease.id).catch(() => undefined);
  }
}
