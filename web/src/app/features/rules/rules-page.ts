import { DatePipe } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { CollectRule, DocumentType, NotInvoiceRule, errorMessage } from '../../shared/models';
import { DocumentsApi } from '../documents/documents.api';

@Component({
  selector: 'app-rules-page',
  imports: [DatePipe],
  template: `
    @if (message(); as m) {
      <p class="notice" [class.error]="m.error">{{ m.text }}</p>
    }

    <h2>Collect rules</h2>
    <p class="muted">
      Mails are collected when subject, preview or attachment name holds an invoice word
      ("Rechnung", "Beleg", …). A collect rule also collects mails without one, e.g. a monthly
      overview of parking sessions. Rules are stored in
      <code>rules/collect.json</code>. They apply to the next mail fetch; to collect older mails
      like it, fetch from a start date.
    </p>
    <form class="add" (submit)="add($event)">
      <label
        >Sender domain
        <input
          type="text"
          [value]="domain()"
          (input)="domain.set(value($event))"
          placeholder="q-park.com"
      /></label>
      <label
        >or sender
        <input
          type="text"
          [value]="sender()"
          (input)="sender.set(value($event))"
          placeholder="noreply@q-park.com"
      /></label>
      <label
        >Subject contains
        <input
          type="text"
          class="wide"
          [value]="subject()"
          (input)="subject.set(value($event))"
          placeholder="Übersicht der Parkvorgänge (optional)"
      /></label>
      <label
        >Type
        <select [value]="type()" (change)="type.set(value($event))">
          <option value="">unknown</option>
          <option value="Statement">Statement (overview of a period)</option>
          <option value="Invoice">Invoice</option>
          <option value="Receipt">Receipt</option>
        </select>
      </label>
      <button
        type="submit"
        class="small"
        [disabled]="busy() || (!domain().trim() && !sender().trim())"
      >
        Add rule
      </button>
    </form>
    <table>
      <thead>
        <tr>
          <th>Sender</th>
          <th>Domain</th>
          <th>Subject contains</th>
          <th>Type</th>
          <th>Created</th>
          <th></th>
        </tr>
      </thead>
      <tbody>
        @for (r of collectRules(); track r.id) {
          <tr>
            <td>{{ r.sender ?? '—' }}</td>
            <td>{{ r.senderDomain ?? '—' }}</td>
            <td>{{ r.subjectContains ?? '—' }}</td>
            <td>{{ r.documentType ?? '—' }}</td>
            <td>{{ r.createdAt | date: 'dd.MM.yyyy' }}</td>
            <td class="num">
              <button class="small secondary" (click)="deleteCollect(r)" [disabled]="busy()">
                Delete
              </button>
            </td>
          </tr>
        } @empty {
          <tr>
            <td colspan="6" class="muted">No collect rules yet.</td>
          </tr>
        }
      </tbody>
    </table>

    <h2>Not-an-invoice rules</h2>
    <p class="muted">
      Mails matching a rule are marked as not an invoice and need no template. Rules are created
      with "Not an invoice" on the Documents page and stored in
      <code>rules/not-invoice.json</code> in the data directory. Deleting a rule sends the mails it
      marked back to processing; mails you marked yourself stay marked.
    </p>
    <table>
      <thead>
        <tr>
          <th>Sender</th>
          <th>Domain</th>
          <th>Subject contains</th>
          <th>Created</th>
          <th></th>
        </tr>
      </thead>
      <tbody>
        @for (r of rules(); track r.id) {
          <tr>
            <td>{{ r.sender ?? '—' }}</td>
            <td>{{ r.senderDomain ?? '—' }}</td>
            <td>{{ r.subjectContains ?? '—' }}</td>
            <td>{{ r.createdAt | date: 'dd.MM.yyyy' }}</td>
            <td class="num">
              <button class="small secondary" (click)="delete(r)" [disabled]="busy()">
                Delete
              </button>
            </td>
          </tr>
        } @empty {
          <tr>
            <td colspan="5" class="muted">No rules yet.</td>
          </tr>
        }
      </tbody>
    </table>
  `,
  styles: `
    code {
      font-size: 0.85rem;
    }
    .num {
      text-align: right;
    }
    h2 + p {
      margin-top: 0;
    }
    h2:not(:first-of-type) {
      margin-top: 2rem;
    }
    .add {
      display: flex;
      flex-wrap: wrap;
      gap: 0.5rem 1rem;
      align-items: end;
      margin-bottom: 0.75rem;
    }
    .add label {
      display: flex;
      flex-direction: column;
      gap: 0.15rem;
      font-size: 0.85rem;
    }
    .add input,
    .add select {
      font: inherit;
      padding: 0.25rem 0.4rem;
      border: 1px solid var(--border);
      border-radius: 4px;
    }
    .add input.wide {
      min-width: 18rem;
    }
  `,
})
export class RulesPage {
  private readonly api = inject(DocumentsApi);
  protected readonly rules = signal<NotInvoiceRule[]>([]);
  protected readonly collectRules = signal<CollectRule[]>([]);
  protected readonly busy = signal(false);
  protected readonly message = signal<{ text: string; error: boolean } | null>(null);

  protected readonly domain = signal('');
  protected readonly sender = signal('');
  protected readonly subject = signal('');
  protected readonly type = signal('');

  constructor() {
    void this.load();
  }

  protected value(event: Event) {
    return (event.target as HTMLInputElement | HTMLSelectElement).value;
  }

  protected async add(event: Event) {
    event.preventDefault();
    await this.run(async () => {
      const rule = await firstValueFrom(
        this.api.addCollectRule({
          senderDomain: this.domain().trim() || null,
          sender: this.sender().trim() || null,
          subjectContains: this.subject().trim() || null,
          documentType: (this.type() || null) as DocumentType | null,
        }),
      );
      this.domain.set('');
      this.sender.set('');
      this.subject.set('');
      this.type.set('');
      return `Collect rule saved. To collect older mails like it, fetch mail from a start date ("${rule.id}").`;
    });
  }

  protected async deleteCollect(rule: CollectRule) {
    if (!confirm(`Delete the collect rule "${rule.id}"? Mails it collected stay.`)) return;
    await this.run(async () => {
      await firstValueFrom(this.api.deleteCollectRule(rule.id));
      return 'Collect rule deleted.';
    });
  }

  protected async delete(rule: NotInvoiceRule) {
    if (!confirm(`Delete the rule "${rule.id}"?`)) return;
    await this.run(async () => {
      const r = await firstValueFrom(this.api.deleteRule(rule.id));
      await firstValueFrom(this.api.process());
      return `Rule deleted; ${r.reset} file(s) processed again.`;
    });
  }

  private async run(action: () => Promise<string>) {
    this.busy.set(true);
    try {
      this.message.set({ text: await action(), error: false });
      await this.load();
    } catch (e) {
      this.message.set({ text: errorMessage(e), error: true });
    } finally {
      this.busy.set(false);
    }
  }

  private async load() {
    try {
      const [rules, collect] = await Promise.all([
        firstValueFrom(this.api.rules()),
        firstValueFrom(this.api.collectRules()),
      ]);
      this.rules.set(rules);
      this.collectRules.set(collect);
    } catch (e) {
      this.message.set({ text: errorMessage(e), error: true });
    }
  }
}
