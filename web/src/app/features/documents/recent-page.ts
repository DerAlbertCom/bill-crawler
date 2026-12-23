import { DatePipe } from '@angular/common';
import { Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { DocumentSearchResult, MailFetchState, ProcessingStatus } from '../../shared/models';
import { Pager } from '../../shared/pager';
import { DocumentActions } from './document-actions';
import { DocumentTable } from './document-table';
import { DocumentsApi } from './documents.api';
import { MailApi } from '../mail/mail.api';
import { MailFetch } from '../mail/mail-fetch';
import { MailFetchPanel } from '../mail/mail-fetch-panel';
import { PortalHint } from '../portals/portal-hint';

export const RECENT_DAYS = 30;
const PAGE_SIZE = 50;

/** Overview of the mails received in the last 30 days, with the actions to collect and process new ones. */
@Component({
  selector: 'app-recent-page',
  imports: [DatePipe, RouterLink, DocumentTable, MailFetchPanel, Pager, PortalHint],
  providers: [DocumentActions],
  templateUrl: './recent-page.html',
})
export class RecentPage {
  private readonly api = inject(DocumentsApi);
  private readonly mailApi = inject(MailApi);
  protected readonly actions = inject(DocumentActions);
  protected readonly fetch = inject(MailFetch);

  protected readonly statuses: ProcessingStatus[] = ['Parsed', 'NeedsTemplate', 'ParseFailed', 'NeedsOcr', 'New', 'NotInvoice'];
  protected readonly status = signal<ProcessingStatus | null>(null);
  protected readonly page = signal(1);
  protected readonly result = signal<DocumentSearchResult | null>(null);
  protected readonly fetchState = signal<MailFetchState | null>(null);

  protected readonly counts = computed(() => new Map(this.result()?.statusCounts.map((c) => [c.status, c.count]) ?? []));
  protected readonly allCount = computed(() =>
    (this.result()?.statusCounts ?? []).filter((c) => c.status !== 'NotInvoice').reduce((sum, c) => sum + c.count, 0),
  );

  constructor() {
    this.actions.reload = () => this.load();
    void this.actions.run('Loading', () => this.load(), true);

    // Show what a fetch brought in once it has finished (it processes the new documents itself).
    let seen = this.fetch.finishedRuns();
    effect(() => {
      const runs = this.fetch.finishedRuns();
      if (runs === seen) return;
      seen = runs;
      untracked(() => void this.actions.run('Loading', () => this.load(), true));
    });
  }

  protected filter(status: ProcessingStatus | null) {
    this.status.set(status);
    this.page.set(1);
    void this.actions.run('Loading', () => this.load(), true);
  }

  protected goTo(page: number) {
    this.page.set(page);
    void this.actions.run('Loading', () => this.load(), true);
  }

  protected import(event: Event) {
    const input = event.target as HTMLInputElement;
    const files = Array.from(input.files ?? []);
    input.value = '';
    return this.actions.import(files);
  }

  private async load() {
    const from = new Date();
    from.setHours(0, 0, 0, 0);
    from.setDate(from.getDate() - RECENT_DAYS);
    const [result, state] = await Promise.all([
      firstValueFrom(this.api.search({ from: from.toISOString(), status: this.status(), page: this.page(), pageSize: PAGE_SIZE })),
      firstValueFrom(this.mailApi.fetchState()),
    ]);
    this.result.set(result);
    this.fetchState.set(state);
  }
}
