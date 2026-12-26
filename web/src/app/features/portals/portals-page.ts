import { DatePipe } from '@angular/common';
import { Component, DestroyRef, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { PortalInfo, PortalJob, errorMessage } from '../../shared/models';
import { PortalsApi } from './portals.api';

const POLL_MS = 1000;

/**
 * Web portals: log in on demand (typing the SMS code here when the portal asks for one) and download invoices.
 * Runs go on in the API; the page polls while one is active, so reloading shows a run that is still going.
 */
@Component({
  selector: 'app-portals-page',
  imports: [DatePipe, FormsModule],
  template: `
    <h2>Portals</h2>
    <p class="muted">
      Invoices downloaded from vendor websites. The login is kept for a while; when it has run out, "Log in" asks for
      the one-time code (SMS) here. Credentials are set with <code>dotnet user-secrets</code>
      (<code>Portals:&lt;name&gt;:Username</code> / <code>Password</code>).
    </p>
    @if (error(); as e) {
      <p class="notice error">{{ e }}</p>
    }
    <table>
      <thead>
        <tr><th>Portal</th><th>Login</th><th>Invoice mails without PDF</th><th>Fetch from</th><th></th></tr>
      </thead>
      <tbody>
        @for (p of portals(); track p.name) {
          <tr>
            <td><strong>{{ p.name }}</strong></td>
            <td>
              @if (!p.needsLogin) {
                <span class="muted">not needed (links in the mails)</span>
              } @else if (!p.hasCredentials) {
                <span class="error-text">no credentials configured</span>
              } @else if (p.sessionSavedAt) {
                session saved {{ p.sessionSavedAt | date: 'dd.MM.yyyy HH:mm' }}
              } @else {
                <span class="muted">not logged in yet</span>
              }
            </td>
            <td>
              @if (p.mailsWithoutInvoice) {
                <span class="pending">{{ p.mailsWithoutInvoice }}</span>
                <span class="muted">since {{ p.oldestMailWithoutInvoice | date: 'dd.MM.yyyy' }}</span>
              } @else {
                <span class="muted">none</span>
              }
            </td>
            <td><input type="date" [(ngModel)]="since[p.name]" [disabled]="active(p.job)" /></td>
            <td class="actions">
              @if (p.needsLogin) {
                <button class="small secondary" (click)="start(p, true)" [disabled]="!p.hasCredentials || active(p.job)">Log in</button>
              }
              <button class="small" (click)="start(p, false)" [disabled]="(p.needsLogin && !p.hasCredentials) || active(p.job)">Fetch invoices</button>
            </td>
          </tr>
          @if (p.job; as job) {
            <tr class="job-row">
              <td colspan="5">
                @switch (job.state) {
                  @case ('WaitingForCode') {
                    <form class="notice code" (ngSubmit)="submitCode(p)">
                      <label for="code-{{ p.name }}">{{ job.codePrompt || 'Enter the one-time code' }}</label>
                      <input id="code-{{ p.name }}" name="code" [(ngModel)]="codes[p.name]" inputmode="numeric"
                             autocomplete="one-time-code" maxlength="10" required autofocus />
                      <button type="submit" class="small" [disabled]="busy()">Submit code</button>
                      <button type="button" class="small secondary" (click)="cancel(p)">Cancel</button>
                    </form>
                  }
                  @case ('Running') {
                    <div class="notice running">
                      <progress></progress>
                      @if (job.notice) {
                        <strong role="alert">{{ job.notice }}</strong>
                      } @else {
                        <span>{{ phaseText(job) }}</span>
                      }
                      <button class="small secondary" (click)="cancel(p)">Stop</button>
                    </div>
                  }
                  @case ('Failed') {
                    <p class="notice error">{{ job.loginOnly ? 'Login' : 'Run' }} failed: {{ job.error }}</p>
                  }
                  @case ('Cancelled') {
                    <p class="notice">Stopped.</p>
                  }
                  @default {
                    <p class="notice">
                      @if (job.loginOnly) {
                        Logged in {{ job.finishedAt | date: 'HH:mm' }}.
                      } @else {
                        Done {{ job.finishedAt | date: 'HH:mm' }}: {{ job.saved }} new invoice(s).
                      }
                    </p>
                  }
                }
              </td>
            </tr>
          }
        } @empty {
          <tr><td colspan="5" class="muted">No portal crawlers.</td></tr>
        }
      </tbody>
    </table>
  `,
  styles: `
    code { font-size: 0.85rem; }
    .actions { text-align: right; white-space: nowrap; display: flex; gap: 0.4rem; justify-content: flex-end; }
    .job-row td { border-top: none; padding-top: 0; }
    .code, .running { display: flex; align-items: center; gap: 0.6rem; flex-wrap: wrap; margin: 0; }
    .code input { width: 8rem; font-size: 1.1rem; letter-spacing: 0.2em; }
    .running progress { width: 8rem; accent-color: var(--accent); }
    .error-text { color: var(--error, #b00020); }
    .pending { font-weight: 600; color: var(--warning, #8a6100); margin-right: 0.3rem; }
  `,
})
export class PortalsPage {
  private readonly api = inject(PortalsApi);
  private timer: ReturnType<typeof setTimeout> | undefined;

  protected readonly portals = signal<PortalInfo[]>([]);
  protected readonly error = signal<string | null>(null);
  protected readonly busy = signal(false);
  protected readonly since: Record<string, string> = {};
  protected readonly codes: Record<string, string> = {};

  private readonly anyActive = computed(() => this.portals().some((p) => this.active(p.job)));

  constructor() {
    inject(DestroyRef).onDestroy(() => clearTimeout(this.timer));
    void this.load();
  }

  protected active(job: PortalJob | null) {
    return job?.state === 'Running' || job?.state === 'WaitingForCode';
  }

  protected phaseText(job: PortalJob) {
    switch (job.phase) {
      case 'login': return 'Logging in…';
      case 'downloading': return this.portals().find((p) => p.name === job.portal)?.needsLogin === false
        ? 'Downloading invoices…'
        : 'Logging in and downloading invoices…';
      default: return `Processing ${job.saved} new invoice(s)…`;
    }
  }

  protected async start(p: PortalInfo, loginOnly: boolean) {
    this.error.set(null);
    const day = this.since[p.name];
    try {
      await firstValueFrom(this.api.start(p.name, loginOnly, day ? new Date(day).toISOString() : null));
    } catch (e) {
      this.error.set(errorMessage(e));
    }
    await this.load();
  }

  protected async submitCode(p: PortalInfo) {
    const code = (this.codes[p.name] ?? '').trim();
    if (!code) return;
    this.busy.set(true);
    try {
      await firstValueFrom(this.api.submitCode(p.name, code));
      this.codes[p.name] = '';
    } catch (e) {
      this.error.set(errorMessage(e));
    } finally {
      this.busy.set(false);
    }
    await this.load();
  }

  protected async cancel(p: PortalInfo) {
    try {
      await firstValueFrom(this.api.cancel(p.name));
    } catch (e) {
      this.error.set(errorMessage(e));
    }
    await this.load();
  }

  private async load() {
    try {
      const portals = await firstValueFrom(this.api.list());
      for (const p of portals) {
        // Fetch from a week before the oldest waiting mail: invoices are dated up to a week before their mail.
        if (!this.since[p.name] && p.oldestMailWithoutInvoice) {
          const from = new Date(p.oldestMailWithoutInvoice);
          from.setDate(from.getDate() - 7);
          this.since[p.name] = from.toISOString().slice(0, 10);
        }
      }
      this.portals.set(portals);
    } catch (e) {
      this.error.set(errorMessage(e));
    }
    clearTimeout(this.timer);
    if (this.anyActive()) this.timer = setTimeout(() => void this.load(), POLL_MS);
  }
}
