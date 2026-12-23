import { CurrencyPipe, DatePipe } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { DocumentItem, ProcessingStatus, errorMessage } from '../../shared/models';
import { DocumentsApi } from './documents.api';
import { DocumentGroup, groupDocuments } from './document-groups';
import { DocumentViewer } from './document-viewer';
import { NotInvoiceChoice, NotInvoiceDialog } from './not-invoice-dialog';

@Component({
  selector: 'app-documents-page',
  imports: [CurrencyPipe, DatePipe, DocumentViewer, NotInvoiceDialog],
  templateUrl: './documents-page.html',
  styleUrl: './documents-page.scss',
})
export class DocumentsPage {
  private readonly api = inject(DocumentsApi);

  protected readonly statuses: ProcessingStatus[] = ['Parsed', 'NeedsTemplate', 'ParseFailed', 'NeedsOcr', 'New', 'NotInvoice'];
  protected readonly documents = signal<DocumentItem[]>([]);
  protected readonly filter = signal<ProcessingStatus | null>(null);
  protected readonly busy = signal<string | null>(null);
  protected readonly message = signal<{ text: string; error: boolean } | null>(null);
  protected readonly viewing = signal<{ documents: DocumentItem[]; start: number } | null>(null);
  protected readonly marking = signal<DocumentGroup | null>(null);

  /** One entry per mail (or other source item), so a mail with PDF, XML and body counts once. */
  protected readonly groups = computed(() => groupDocuments(this.documents()));

  /** Everything except what is not an invoice; those only show under their own filter. */
  protected readonly invoiceGroups = computed(() => this.groups().filter((g) => g.status !== 'NotInvoice'));

  protected readonly visible = computed(() => {
    const f = this.filter();
    return f ? this.groups().filter((g) => g.status === f) : this.invoiceGroups();
  });

  protected readonly counts = computed(() => {
    const counts = new Map<ProcessingStatus, number>();
    for (const g of this.groups()) counts.set(g.status, (counts.get(g.status) ?? 0) + 1);
    return counts;
  });

  protected readonly total = computed(() =>
    this.visible().reduce((sum, g) => sum + (g.invoice?.grossAmount ?? 0), 0),
  );

  constructor() {
    void this.reload();
  }

  protected fileUrl(d: DocumentItem) {
    return this.api.fileUrl(d.id);
  }

  /** Opens the viewer dialog; ctrl/cmd/middle click keeps the browser's own new-tab behaviour. */
  protected view(event: MouseEvent, group: DocumentGroup, start: number) {
    if (event.ctrlKey || event.metaKey || event.shiftKey || event.button !== 0) return;
    event.preventDefault();
    this.viewing.set({ documents: group.documents, start });
  }

  /** Only while the mail has no invoice yet: once one file is parsed, the others need no template. */
  protected canLearn(g: DocumentGroup, d: DocumentItem) {
    return g.status !== 'Parsed' && (d.status === 'NeedsTemplate' || d.status === 'ParseFailed');
  }

  /** A mail that has no invoice yet can be marked as not being one. */
  protected canMarkNotInvoice(g: DocumentGroup) {
    return g.status !== 'Parsed' && g.status !== 'NotInvoice';
  }

  protected async markNotInvoice({ group, rule }: NotInvoiceChoice) {
    await this.run('Marking as not an invoice', async () => {
      const r = await firstValueFrom(this.api.markNotInvoice(group.documents[0].id, rule));
      await firstValueFrom(this.api.process());
      this.documents.set(await firstValueFrom(this.api.list()));
      return r.rule
        ? `Marked as not an invoice. Rule "${r.rule.id}" saved; it also marked ${r.alsoMatched} file(s) of other mails.`
        : 'Marked as not an invoice.';
    });
  }

  protected async markInvoice(group: DocumentGroup) {
    await this.run('Marking as invoice', async () => {
      await firstValueFrom(this.api.markInvoice(group.documents[0].id));
      await firstValueFrom(this.api.process());
      this.documents.set(await firstValueFrom(this.api.list()));
      return group.ruleId
        ? `Marked as an invoice; rule "${group.ruleId}" no longer applies to this mail.`
        : 'Marked as an invoice.';
    });
  }

  protected async reload() {
    await this.run('Loading', async () => this.documents.set(await firstValueFrom(this.api.list())));
  }

  protected async fetchMail() {
    await this.run('Fetching mail', async () => {
      const r = await firstValueFrom(this.api.fetchMail());
      await firstValueFrom(this.api.process());
      this.documents.set(await firstValueFrom(this.api.list()));
      return `Scanned ${r.scanned} mails: ${r.saved} new, ${r.alreadyStored} already stored.`;
    });
  }

  protected async process(reprocess: boolean) {
    await this.run('Processing', async () => {
      const r = await firstValueFrom(this.api.process(reprocess));
      this.documents.set(await firstValueFrom(this.api.list()));
      return `${r.length} document(s) processed.`;
    });
  }

  protected async import(event: Event) {
    const input = event.target as HTMLInputElement;
    const files = Array.from(input.files ?? []);
    input.value = '';
    await this.run('Importing', async () => {
      for (const file of files) await firstValueFrom(this.api.import(file));
      await firstValueFrom(this.api.process());
      this.documents.set(await firstValueFrom(this.api.list()));
      return `${files.length} file(s) imported.`;
    });
  }

  protected async learn(d: DocumentItem) {
    const hint = prompt('Optional note for the AI (e.g. which total is the right one):') ?? undefined;
    await this.run(`Learning template for ${d.fileName}`, async () => {
      const r = await firstValueFrom(this.api.learnTemplate(d.id, hint));
      if (!r.success) throw new Error(`No valid template after ${r.attempts} attempt(s): ${r.problems.join('; ')}`);
      await firstValueFrom(this.api.process());
      this.documents.set(await firstValueFrom(this.api.list()));
      return `Template "${r.template?.id}" learned by ${r.model} in ${r.attempts} attempt(s).`;
    });
  }

  private async run(label: string, action: () => Promise<string | void>) {
    this.busy.set(label);
    this.message.set(null);
    try {
      const text = await action();
      if (text) this.message.set({ text, error: false });
    } catch (e) {
      this.message.set({ text: errorMessage(e), error: true });
    } finally {
      this.busy.set(null);
    }
  }
}
