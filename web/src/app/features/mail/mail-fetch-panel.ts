import { DatePipe, PercentPipe } from '@angular/common';
import { Component, computed, inject } from '@angular/core';
import { MailFetch, duration } from './mail-fetch';

/** Shows the running (or last) background fetch: progress bar, counts, elapsed time and an estimate of what is left. */
@Component({
  selector: 'app-mail-fetch-panel',
  imports: [DatePipe, PercentPipe],
  template: `
    @if (fetch.error(); as error) {
      <p class="notice error">{{ error }}</p>
    }
    @if (fetch.job(); as job) {
      @if (job.state === 'Running') {
        <section class="notice panel" aria-live="polite">
          <div class="head">
            <strong>
              {{ job.phase === 'processing' ? 'Processing the new documents'
                : job.phase === 'portals' ? 'Downloading invoices linked in the new mails'
                : job.collectRuleId ? 'Fetching the mails of collect rule ' + job.collectRuleId
                : job.newMailOnly ? 'Fetching new mail' : 'Fetching mail' }}
              @if (job.since) {
                <span class="muted">since {{ job.since | date: 'dd.MM.yyyy' }}</span>
              }
            </strong>
            <button class="small secondary" (click)="fetch.stop()">Stop</button>
          </div>
          @if (job.phase !== 'fetching') {
            <progress></progress>
          } @else {
            <progress [value]="job.progress" max="1"></progress>
          }
          <div class="figures">
            <span>{{ job.scanned }} mails scanned</span>
            <span>{{ job.saved }} new</span>
            <span>{{ job.alreadyStored }} already stored</span>
            @if (job.skippedInFolders) {
              <span>{{ job.skippedInFolders }} skipped (Deleted Items / Junk)</span>
            }
            @if (job.scannedThrough) {
              <span>now at {{ job.scannedThrough | date: 'dd.MM.yyyy' }}</span>
            }
            <span>{{ job.progress | percent }}</span>
            <span>{{ elapsed() }} elapsed</span>
            <span>{{ remaining() }}</span>
          </div>
        </section>
      } @else if (job.state === 'Failed') {
        <p class="notice error">Mail fetch failed after {{ job.scanned }} mails ({{ job.saved }} new): {{ job.error }}</p>
      } @else {
        <p class="notice">
          {{ job.state === 'Cancelled' ? 'Mail fetch stopped' : 'Mail fetch done' }}:
          {{ job.scanned }} mails scanned, {{ job.saved }} new, {{ job.alreadyStored }} already stored,
          @if (job.skippedInFolders) {
            {{ job.skippedInFolders }} skipped in Deleted Items / Junk,
          }
          @if (job.fromPortals) {
            {{ job.fromPortals }} invoice(s) downloaded from links in the new mails,
          }
          in {{ elapsed() }}.
          @if (job.state === 'Cancelled' && job.scannedThrough) {
            Got up to {{ job.scannedThrough | date: 'dd.MM.yyyy' }}.
          }
        </p>
      }
    }
  `,
  styles: `
    .panel { display: flex; flex-direction: column; gap: 0.4rem; }
    .head { display: flex; justify-content: space-between; align-items: center; gap: 1rem; }
    progress { width: 100%; height: 0.6rem; accent-color: var(--accent); }
    .figures { display: flex; flex-wrap: wrap; gap: 0.25rem 1rem; font-size: 0.85rem; }
  `,
})
export class MailFetchPanel {
  protected readonly fetch = inject(MailFetch);

  private readonly elapsedMs = computed(() => {
    const job = this.fetch.job();
    if (!job) return 0;
    const end = job.finishedAt ? Date.parse(job.finishedAt) : this.fetch.now();
    return end - Date.parse(job.startedAt);
  });

  protected readonly elapsed = computed(() => duration(this.elapsedMs()));

  /** Extrapolates from the share of the time span scanned so far; mail is not spread evenly, hence "about". */
  protected readonly remaining = computed(() => {
    const job = this.fetch.job();
    if (!job || job.phase !== 'fetching') return '';
    const p = job.progress;
    if (p < 0.02 || this.elapsedMs() < 5000) return 'estimating time left…';
    return `about ${duration((this.elapsedMs() * (1 - p)) / p)} left`;
  });
}
