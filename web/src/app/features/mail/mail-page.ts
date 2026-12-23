import { DatePipe } from '@angular/common';
import { Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { CollectRule, MailFetchState, errorMessage } from '../../shared/models';
import { DocumentsApi } from '../documents/documents.api';
import { localDayStart } from '../documents/document-actions';
import { MailFetch } from './mail-fetch';
import { MailFetchPanel } from './mail-fetch-panel';
import { MailApi } from './mail.api';

/**
 * Fetching mail: new mail since the last fetch, older mail from a date, or only one collect rule's sender (e.g. after
 * adding the rule). The fetch runs in the API; the panel shows its progress, also after leaving and coming back.
 */
@Component({
  selector: 'app-mail-page',
  imports: [DatePipe, RouterLink, MailFetchPanel],
  template: `
    <h2>Mail</h2>
    <p class="muted">
      A fetch reads the list of mails (sender, subject, preview, attachment names) and collects the
      mails that look like invoices: an invoice word such as "Rechnung" or "Beleg" in subject,
      preview or attachment name, or a
      <a routerLink="/rules">collect rule</a>. Only those are downloaded; mails already stored are
      skipped. New documents are processed right after.
    </p>
    @if (error(); as e) {
      <p class="notice error">{{ e }}</p>
    }

    <section class="card">
      <h3>New mail</h3>
      <p class="muted">
        @if (state(); as s) {
          Continues from {{ s.scannedThrough | date: 'dd.MM.yyyy HH:mm' }}, where the last fetch
          stopped.
        } @else {
          Mail has not been fetched yet; the first fetch looks back 90 days
          (<code>Mail:DefaultLookbackDays</code>).
        }
      </p>
      <button (click)="fetch.start()" [disabled]="fetch.running()">Fetch new mail</button>
    </section>

    <section class="card">
      <h3>Older mail</h3>
      <form class="row" (submit)="$event.preventDefault(); fetchOlder()">
        <label
          >Received since
          <input
            type="date"
            [value]="from()"
            (input)="from.set(value($event))"
            [disabled]="fetch.running()"
          />
        </label>
        <label
          >From
          <select [value]="rule()" (change)="rule.set(value($event))" [disabled]="fetch.running()">
            <option value="" [selected]="!rule()">all senders</option>
            @for (r of rules(); track r.id) {
              <option [value]="r.id" [selected]="r.id === rule()">{{ describe(r) }}</option>
            }
          </select>
        </label>
        <button type="submit" class="secondary" [disabled]="fetch.running() || !from()">
          Fetch from this date
        </button>
      </form>
      <p class="muted">
        @if (rule()) {
          Searches the mailbox for this sender only: takes seconds, even for years of mail.
        } @else {
          Reads every mail since that date (about 6 seconds per 1,000 mails). Does not change where
          "new mail" continues.
        }
      </p>
    </section>

    <app-mail-fetch-panel />
    @if (!fetch.running() && fetch.job()?.state === 'Completed') {
      <p>
        <a routerLink="/documents">Show the last 30 days</a> ·
        <a routerLink="/documents/search">search all documents</a>
      </p>
    }
  `,
  styles: `
    .card {
      border: 1px solid var(--border);
      border-radius: 6px;
      padding: 0.75rem 1rem;
      margin-bottom: 1rem;
    }
    .card h3 {
      margin: 0 0 0.4rem;
      font-size: 1rem;
    }
    .card p {
      margin: 0.4rem 0;
    }
    .row {
      display: flex;
      flex-wrap: wrap;
      gap: 0.5rem 1rem;
      align-items: end;
    }
    .row label {
      display: flex;
      flex-direction: column;
      gap: 0.15rem;
      font-size: 0.85rem;
    }
    .row input,
    .row select {
      font: inherit;
      padding: 0.25rem 0.4rem;
      border: 1px solid var(--border);
      border-radius: 4px;
    }
    code {
      font-size: 0.85rem;
    }
  `,
})
export class MailPage {
  private readonly mailApi = inject(MailApi);
  private readonly documentsApi = inject(DocumentsApi);
  protected readonly fetch = inject(MailFetch);

  protected readonly state = signal<MailFetchState | null>(null);
  protected readonly rules = signal<CollectRule[]>([]);
  protected readonly error = signal<string | null>(null);
  /** `yyyy-MM-dd`. */
  protected readonly from = signal('');
  /** Collect rule id; empty: all senders. */
  protected readonly rule = signal(inject(ActivatedRoute).snapshot.queryParamMap.get('rule') ?? '');

  protected readonly selectedRule = computed(
    () => this.rules().find((r) => r.id === this.rule()) ?? null,
  );

  constructor() {
    if (this.rule() && !this.from()) this.from.set(`${new Date().getFullYear()}-01-01`);
    void this.load();
    // The new-mail mark moves with a finished fetch.
    let seen = this.fetch.finishedRuns();
    effect(() => {
      const runs = this.fetch.finishedRuns();
      if (runs === seen) return;
      seen = runs;
      untracked(() => void this.load());
    });
  }

  protected describe(rule: CollectRule) {
    const from = rule.sender ?? rule.senderDomain;
    return rule.subjectContains ? `${from} – "${rule.subjectContains}"` : `${from}`;
  }

  protected fetchOlder() {
    const day = this.from();
    return day ? this.fetch.start(localDayStart(day), this.rule() || null) : undefined;
  }

  protected value(event: Event) {
    return (event.target as HTMLInputElement | HTMLSelectElement).value;
  }

  private async load() {
    try {
      const [state, rules] = await Promise.all([
        firstValueFrom(this.mailApi.fetchState()),
        firstValueFrom(this.documentsApi.collectRules()),
      ]);
      this.state.set(state);
      this.rules.set(rules);
    } catch (e) {
      this.error.set(errorMessage(e));
    }
  }
}
