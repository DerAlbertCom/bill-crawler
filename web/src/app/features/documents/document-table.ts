import { CurrencyPipe, DatePipe } from '@angular/common';
import { Component, inject, input, signal } from '@angular/core';
import { DocumentGroup, DocumentItem } from '../../shared/models';
import { DocumentActions } from './document-actions';
import { DocumentViewer } from './document-viewer';
import { DocumentsApi } from './documents.api';
import { NotInvoiceDialog } from './not-invoice-dialog';

/** One row per mail with its files, status and parsed figures; the actions go through the page's DocumentActions. */
@Component({
  selector: 'app-document-table',
  imports: [CurrencyPipe, DatePipe, DocumentViewer, NotInvoiceDialog],
  templateUrl: './document-table.html',
  styleUrl: './document-table.scss',
})
export class DocumentTable {
  private readonly api = inject(DocumentsApi);
  protected readonly actions = inject(DocumentActions);

  readonly groups = input<DocumentGroup[]>([]);
  /** Gross sum per currency of all matches (not only this page). */
  readonly totals = input<{ currency: string; gross: number }[]>([]);
  readonly totalLabel = input('Total of the listed invoices');
  readonly emptyText = input('No documents.');

  protected readonly viewing = signal<{ documents: DocumentItem[]; start: number } | null>(null);
  protected readonly marking = signal<DocumentGroup | null>(null);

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
}
