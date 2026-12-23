import { Component, ElementRef, computed, effect, inject, input, linkedSignal, output, viewChild } from '@angular/core';
import { DomSanitizer } from '@angular/platform-browser';
import { DocumentItem } from '../../shared/models';
import { DocumentsApi } from './documents.api';

type ViewMode = 'image' | 'pdf' | 'sandboxed' | 'unsupported';

/** Shows stored documents in a modal dialog instead of downloading them, paging through all files of a mail. */
@Component({
  selector: 'app-document-viewer',
  templateUrl: './document-viewer.html',
  styleUrl: './document-viewer.scss',
  host: { '(document:keydown)': 'keydown($event)' },
})
export class DocumentViewer {
  private readonly api = inject(DocumentsApi);
  private readonly sanitizer = inject(DomSanitizer);
  private readonly dialog = viewChild.required<ElementRef<HTMLDialogElement>>('dialog');

  /** The files to page through; empty keeps the dialog closed. */
  readonly documents = input<DocumentItem[]>([]);
  readonly start = input(0);
  readonly closed = output<void>();

  protected readonly index = linkedSignal(() => this.start());
  protected readonly document = computed(() => this.documents()[this.index()] ?? null);

  protected readonly url = computed(() => {
    const d = this.document();
    return d ? this.api.fileUrl(d.id) : '';
  });
  protected readonly downloadUrl = computed(() => `${this.url()}?download=true`);
  protected readonly safeUrl = computed(() => this.sanitizer.bypassSecurityTrustResourceUrl(this.url()));

  protected readonly mode = computed<ViewMode>(() => {
    const d = this.document();
    if (!d) return 'unsupported';
    const ext = d.fileName.toLowerCase().split('.').pop();
    switch (d.kind) {
      // Browsers other than Safari cannot render TIFF.
      case 'Image': return ext === 'tif' || ext === 'tiff' ? 'unsupported' : 'image';
      case 'Pdf': return 'pdf';
      case 'Html':
      case 'MailBody':
      case 'EInvoiceXml': return 'sandboxed';
      default: return 'unsupported';
    }
  });

  constructor() {
    effect(() => {
      const dialog = this.dialog().nativeElement;
      if (this.document() && !dialog.open) dialog.showModal();
      else if (!this.document() && dialog.open) dialog.close();
    });
  }

  protected go(index: number) {
    const count = this.documents().length;
    if (count) this.index.set((index + count) % count);
  }

  protected keydown(event: KeyboardEvent) {
    if (!this.dialog().nativeElement.open || this.documents().length < 2) return;
    if (event.key === 'ArrowLeft') this.go(this.index() - 1);
    else if (event.key === 'ArrowRight') this.go(this.index() + 1);
  }

  protected close() {
    this.dialog().nativeElement.close();
  }

  /** Closes when the backdrop (the dialog element itself, outside its content) is clicked. */
  protected backdropClick(event: MouseEvent) {
    if (event.target === this.dialog().nativeElement) this.close();
  }
}
