import { DatePipe } from '@angular/common';
import { Component, computed, effect, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { PortalInfo } from '../../shared/models';
import { MailFetch } from '../documents/mail-fetch';
import { PortalsApi } from './portals.api';

/** Notice on the documents page: mails announced an invoice whose PDF is still on a portal. Reloads after each mail fetch. */
@Component({
  selector: 'app-portal-hint',
  imports: [DatePipe, RouterLink],
  template: `
    @for (p of waiting(); track p.name) {
      <p class="notice">
        <strong>{{ p.name }}</strong>: {{ p.mailsWithoutInvoice }} invoice mail(s) without PDF since
        {{ p.oldestMailWithoutInvoice | date: 'dd.MM.yyyy' }}.
        <a routerLink="/portals">Fetch the invoices from the portal</a>
      </p>
    }
  `,
})
export class PortalHint {
  private readonly api = inject(PortalsApi);
  private readonly fetch = inject(MailFetch);
  private readonly portals = signal<PortalInfo[]>([]);

  protected readonly waiting = computed(() => this.portals().filter((p) => p.mailsWithoutInvoice > 0));

  constructor() {
    effect(() => {
      this.fetch.finishedRuns(); // reload after every finished mail fetch
      void this.load();
    });
  }

  private async load() {
    try {
      this.portals.set(await firstValueFrom(this.api.list()));
    } catch {
      // The hint is optional; the page shows API errors elsewhere.
    }
  }
}
