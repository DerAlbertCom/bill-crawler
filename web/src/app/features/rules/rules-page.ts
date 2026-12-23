import { DatePipe } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { CollectRule, NotInvoiceRule, errorMessage } from '../../shared/models';
import { DocumentsApi } from '../documents/documents.api';
import { RuleDialog, RuleDialogRequest, RuleDialogResult } from './rule-dialog';

@Component({
  selector: 'app-rules-page',
  imports: [DatePipe, RouterLink, RuleDialog],
  template: `
    @if (message(); as m) {
      <p class="notice" [class.error]="m.error">{{ m.text }}</p>
    }

    <header class="head">
      <h2>Collect rules</h2>
      <button class="small" (click)="open('collect', null)" [disabled]="busy()">
        Add collect rule
      </button>
    </header>
    <p class="muted">
      Mails are collected when subject, preview or attachment name holds an invoice word
      ("Rechnung", "Beleg", …). A collect rule also collects mails without one, e.g. a monthly
      overview of parking sessions. Rules are stored in
      <code>rules/collect.json</code> and apply to every mail fetch; "Fetch older mails" collects
      the sender's earlier mails.
    </p>
    @if (collectError(); as e) {
      <p class="notice error">Collect rules could not be loaded: {{ e }}</p>
    }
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
              <a class="button small secondary" routerLink="/mail" [queryParams]="{ rule: r.id }"
                >Fetch older mails</a
              >
              <button class="small secondary" (click)="open('collect', r)" [disabled]="busy()">
                Edit
              </button>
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

    <header class="head">
      <h2>Not-an-invoice rules</h2>
      <button class="small" (click)="open('notInvoice', null)" [disabled]="busy()">Add rule</button>
    </header>
    <p class="muted">
      Mails matching a rule are marked as not an invoice and need no template. Rules are usually
      created with "Not an invoice" on the Documents page and stored in
      <code>rules/not-invoice.json</code> in the data directory. Changing or deleting a rule sends
      the mails it marked back to processing; mails you marked yourself stay marked.
    </p>
    @if (rulesError(); as e) {
      <p class="notice error">Not-an-invoice rules could not be loaded: {{ e }}</p>
    }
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
              <button class="small secondary" (click)="open('notInvoice', r)" [disabled]="busy()">
                Edit
              </button>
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

    <app-rule-dialog
      [request]="dialog()"
      [busy]="busy()"
      [error]="dialogError()"
      (confirmed)="save($event)"
      (closed)="dialog.set(null)"
    />
  `,
  styles: `
    code {
      font-size: 0.85rem;
    }
    .head {
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: 1rem;
    }
    .head:not(:first-of-type) {
      margin-top: 2rem;
    }
    .num {
      text-align: right;
      white-space: nowrap;
    }
    .num > * + * {
      margin-left: 0.4rem;
    }
  `,
})
export class RulesPage {
  private readonly api = inject(DocumentsApi);
  protected readonly rules = signal<NotInvoiceRule[]>([]);
  protected readonly collectRules = signal<CollectRule[]>([]);
  protected readonly rulesError = signal<string | null>(null);
  protected readonly collectError = signal<string | null>(null);
  protected readonly busy = signal(false);
  protected readonly message = signal<{ text: string; error: boolean } | null>(null);

  /** The rule in the dialog; null: dialog closed. */
  protected readonly dialog = signal<RuleDialogRequest | null>(null);
  protected readonly dialogError = signal<string | null>(null);

  constructor() {
    void this.load();
  }

  protected open(kind: RuleDialogRequest['kind'], rule: CollectRule | NotInvoiceRule | null) {
    this.dialogError.set(null);
    this.dialog.set({ kind, rule });
  }

  /** Saves the dialog's rule; on an error the dialog stays open with the message. */
  protected async save(result: RuleDialogResult) {
    const request = this.dialog();
    if (!request) return;
    const conditions = {
      sender: result.sender,
      senderDomain: result.senderDomain,
      subjectContains: result.subjectContains,
    };
    this.busy.set(true);
    this.dialogError.set(null);
    try {
      this.message.set({ text: await this.store(request, conditions, result), error: false });
      this.dialog.set(null);
      await this.load();
    } catch (e) {
      this.dialogError.set(errorMessage(e));
    } finally {
      this.busy.set(false);
    }
  }

  private async store(
    request: RuleDialogRequest,
    conditions: Omit<RuleDialogResult, 'documentType'>,
    result: RuleDialogResult,
  ) {
    if (request.kind === 'collect') {
      const body = { ...conditions, documentType: result.documentType };
      if (!request.rule) {
        const rule = await firstValueFrom(this.api.addCollectRule(body));
        return `Collect rule "${rule.id}" saved. "Fetch older mails" collects the mails it would have found before.`;
      }
      await firstValueFrom(this.api.updateCollectRule(request.rule.id, body));
      return 'Collect rule changed. It applies to the next fetch; "Fetch older mails" collects what it matches now.';
    }
    if (!request.rule) {
      const r = await firstValueFrom(this.api.addRule(conditions));
      return `Rule "${r.rule.id}" saved; ${r.marked} stored file(s) marked as not an invoice.`;
    }
    const r = await firstValueFrom(this.api.updateRule(request.rule.id, conditions));
    await firstValueFrom(this.api.process());
    return `Rule changed: ${r.marked} file(s) newly marked, ${r.reset} file(s) it no longer matches processed again.`;
  }

  protected deleteCollect(rule: CollectRule) {
    if (!confirm(`Delete the collect rule "${rule.id}"? Mails it collected stay.`)) return;
    return this.run(async () => {
      await firstValueFrom(this.api.deleteCollectRule(rule.id));
      return 'Collect rule deleted.';
    });
  }

  protected delete(rule: NotInvoiceRule) {
    if (!confirm(`Delete the rule "${rule.id}"?`)) return;
    return this.run(async () => {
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

  /** Each list on its own, so one failing request does not hide the other list. */
  private async load() {
    await Promise.all([
      firstValueFrom(this.api.rules()).then(
        (rules) => (this.rules.set(rules), this.rulesError.set(null)),
        (e) => this.rulesError.set(errorMessage(e)),
      ),
      firstValueFrom(this.api.collectRules()).then(
        (rules) => (this.collectRules.set(rules), this.collectError.set(null)),
        (e) => this.collectError.set(errorMessage(e)),
      ),
    ]);
  }
}
