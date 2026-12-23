import { DatePipe } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { NotInvoiceRule, errorMessage } from '../../shared/models';
import { DocumentsApi } from '../documents/documents.api';

@Component({
  selector: 'app-rules-page',
  imports: [DatePipe],
  template: `
    <h2>Not-an-invoice rules</h2>
    <p class="muted">
      Mails matching a rule are marked as not an invoice and need no template. Rules are created with
      "Not an invoice" on the Documents page and stored in <code>rules/not-invoice.json</code> in the data directory.
      Deleting a rule sends the mails it marked back to processing; mails you marked yourself stay marked.
    </p>
    @if (message(); as m) {
      <p class="notice" [class.error]="m.error">{{ m.text }}</p>
    }
    <table>
      <thead>
        <tr><th>Sender</th><th>Domain</th><th>Subject contains</th><th>Created</th><th></th></tr>
      </thead>
      <tbody>
        @for (r of rules(); track r.id) {
          <tr>
            <td>{{ r.sender ?? '—' }}</td>
            <td>{{ r.senderDomain ?? '—' }}</td>
            <td>{{ r.subjectContains ?? '—' }}</td>
            <td>{{ r.createdAt | date: 'dd.MM.yyyy' }}</td>
            <td class="num"><button class="small secondary" (click)="delete(r)" [disabled]="busy()">Delete</button></td>
          </tr>
        } @empty {
          <tr><td colspan="5" class="muted">No rules yet.</td></tr>
        }
      </tbody>
    </table>
  `,
  styles: `
    code { font-size: 0.85rem; }
    .num { text-align: right; }
  `,
})
export class RulesPage {
  private readonly api = inject(DocumentsApi);
  protected readonly rules = signal<NotInvoiceRule[]>([]);
  protected readonly busy = signal(false);
  protected readonly message = signal<{ text: string; error: boolean } | null>(null);

  constructor() {
    void this.load();
  }

  protected async delete(rule: NotInvoiceRule) {
    if (!confirm(`Delete the rule "${rule.id}"?`)) return;
    this.busy.set(true);
    try {
      const r = await firstValueFrom(this.api.deleteRule(rule.id));
      await firstValueFrom(this.api.process());
      this.message.set({ text: `Rule deleted; ${r.reset} file(s) processed again.`, error: false });
      await this.load();
    } catch (e) {
      this.message.set({ text: errorMessage(e), error: true });
    } finally {
      this.busy.set(false);
    }
  }

  private async load() {
    try {
      this.rules.set(await firstValueFrom(this.api.rules()));
    } catch (e) {
      this.message.set({ text: errorMessage(e), error: true });
    }
  }
}
