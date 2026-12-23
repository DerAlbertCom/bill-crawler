import { DestroyRef, Injectable, computed, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { MailFetchJob, errorMessage } from '../../shared/models';
import { MailApi } from './mail.api';

const POLL_MS = 1000;

/**
 * The background mail fetch: starts it and polls its status while it runs. App-wide, so leaving the page and coming
 * back (or reloading) shows the run that is still going.
 */
@Injectable({ providedIn: 'root' })
export class MailFetch {
  private readonly api = inject(MailApi);
  private timer: ReturnType<typeof setTimeout> | undefined;

  readonly job = signal<MailFetchJob | null>(null);
  readonly error = signal<string | null>(null);
  /** Counts the runs seen to finish, so pages can reload once per run. */
  readonly finishedRuns = signal(0);
  /** Ticks every poll, so elapsed time and estimate keep moving between status changes. */
  readonly now = signal(Date.now());

  readonly running = computed(() => this.job()?.state === 'Running');

  constructor() {
    inject(DestroyRef).onDestroy(() => clearTimeout(this.timer));
    void this.poll();
  }

  /**
   * Without `since`: new mail since the last fetch; with `since` (ISO instant): older mail from then on.
   * With `collectRuleId`: only the mails of that collect rule's sender.
   */
  async start(since: string | null = null, collectRuleId: string | null = null) {
    this.error.set(null);
    try {
      this.job.set(await firstValueFrom(this.api.startFetch(since, collectRuleId)));
      this.schedule();
    } catch (e) {
      this.error.set(errorMessage(e));
      void this.poll(); // e.g. 409: show the run that is going on
    }
  }

  async stop() {
    try {
      this.job.set(await firstValueFrom(this.api.cancelFetch()));
    } catch (e) {
      this.error.set(errorMessage(e));
    }
  }

  private async poll() {
    try {
      const wasRunning = this.running();
      const job = await firstValueFrom(this.api.fetchJob());
      this.job.set(job);
      this.now.set(Date.now());
      if (wasRunning && job?.state !== 'Running') this.finishedRuns.update((n) => n + 1);
    } catch {
      // The API may be restarting; keep trying while a run was going on.
    }
    if (this.running()) this.schedule();
  }

  private schedule() {
    clearTimeout(this.timer);
    this.timer = setTimeout(() => void this.poll(), POLL_MS);
  }
}

/** `m:ss` or `h:mm:ss`. */
export function duration(ms: number) {
  const total = Math.max(0, Math.round(ms / 1000));
  const h = Math.floor(total / 3600);
  const m = Math.floor((total % 3600) / 60);
  const s = String(total % 60).padStart(2, '0');
  return h ? `${h}:${String(m).padStart(2, '0')}:${s}` : `${m}:${s}`;
}
