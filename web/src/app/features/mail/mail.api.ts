import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { MailFetchJob, MailFetchState } from '../../shared/models';

/** The background mail fetch. Signing in to the mailbox stays a CLI step (`bill-crawler mail login`). */
@Injectable({ providedIn: 'root' })
export class MailApi {
  private readonly http = inject(HttpClient);

  /**
   * Starts the background fetch. Without `since`: new mail since the last fetch; with `since` (ISO instant): from then on.
   * With `collectRuleId`: only the mails from that collect rule's sender or domain. 409 while one runs.
   */
  startFetch(since: string | null = null, collectRuleId: string | null = null) {
    return this.http.post<MailFetchJob>('/api/mail/fetch/job', { since, collectRuleId });
  }

  /** The current or last background fetch; null when none ran since the API started. */
  fetchJob() {
    return this.http.get<MailFetchJob | null>('/api/mail/fetch/job');
  }

  cancelFetch() {
    return this.http.post<MailFetchJob | null>('/api/mail/fetch/job/cancel', {});
  }

  /** How far new mail has been fetched; null before the first fetch. */
  fetchState() {
    return this.http.get<MailFetchState | null>('/api/mail/fetch/state');
  }
}
