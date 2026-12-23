import { Injectable, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { DocumentGroup, DocumentItem, errorMessage } from '../../shared/models';
import { DocumentsApi } from './documents.api';
import { NotInvoiceChoice } from './not-invoice-dialog';

/**
 * What a documents page can do, with one busy indicator and one message line.
 * Provided per page; the page sets `reload` to refresh its own list after a change.
 */
@Injectable()
export class DocumentActions {
  private readonly api = inject(DocumentsApi);

  readonly busy = signal<string | null>(null);
  readonly message = signal<{ text: string; error: boolean } | null>(null);
  reload: () => Promise<void> = async () => {};

  /** `keepMessage`: leave the last message standing (e.g. while paging), unless this one fails. */
  async run(label: string, action: () => Promise<string | void>, keepMessage = false) {
    this.busy.set(label);
    if (!keepMessage) this.message.set(null);
    try {
      const text = await action();
      if (text) this.message.set({ text, error: false });
    } catch (e) {
      this.message.set({ text: errorMessage(e), error: true });
    } finally {
      this.busy.set(null);
    }
  }

  process(reprocess: boolean) {
    return this.run('Processing', async () => {
      const r = await firstValueFrom(this.api.process(reprocess));
      await this.reload();
      return `${r.length} document(s) processed.`;
    });
  }

  import(files: File[]) {
    return this.run('Importing', async () => {
      for (const file of files) await firstValueFrom(this.api.import(file));
      await this.finish();
      return `${files.length} file(s) imported.`;
    });
  }

  learn(d: DocumentItem) {
    const hint = prompt('Optional note for the AI (e.g. which total is the right one):') ?? undefined;
    return this.run(`Learning template for ${d.fileName}`, async () => {
      const r = await firstValueFrom(this.api.learnTemplate(d.id, hint));
      if (!r.success) throw new Error(`No valid template after ${r.attempts} attempt(s): ${r.problems.join('; ')}`);
      await this.finish();
      return `Template "${r.template?.id}" learned by ${r.model} in ${r.attempts} attempt(s).`;
    });
  }

  markNotInvoice({ group, rule }: NotInvoiceChoice) {
    return this.run('Marking as not an invoice', async () => {
      const r = await firstValueFrom(this.api.markNotInvoice(group.documents[0].id, rule));
      await this.finish();
      return r.rule
        ? `Marked as not an invoice. Rule "${r.rule.id}" saved; it also marked ${r.alsoMatched} file(s) of other mails.`
        : 'Marked as not an invoice.';
    });
  }

  markInvoice(group: DocumentGroup) {
    return this.run('Marking as invoice', async () => {
      await firstValueFrom(this.api.markInvoice(group.documents[0].id));
      await this.finish();
      return group.ruleId ? `Marked as an invoice; rule "${group.ruleId}" no longer applies to this mail.` : 'Marked as an invoice.';
    });
  }

  /** Processes what is new and refreshes the page. */
  private async finish() {
    await firstValueFrom(this.api.process());
    await this.reload();
  }
}

export function formatDate(iso: string) {
  return new Date(iso).toLocaleDateString('de-DE', { day: '2-digit', month: '2-digit', year: 'numeric' });
}

/** `yyyy-MM-dd` from a date input as the ISO instant of that local midnight, plus `addDays`. */
export function localDayStart(day: string, addDays = 0) {
  const [y, m, d] = day.split('-').map(Number);
  return new Date(y, m - 1, d + addDays).toISOString();
}
