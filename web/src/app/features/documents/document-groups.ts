import { DocumentItem, DocumentKind, InvoiceData, ProcessingStatus } from '../../shared/models';

/** All files of one source item (a mail and its attachments), counted as one invoice. */
export interface DocumentGroup {
  id: string;
  /** Viewing order: the invoice first, the mail body last. */
  documents: DocumentItem[];
  status: ProcessingStatus;
  sender: string | null;
  subject: string | null;
  sourceType: string;
  receivedAt: string | null;
  invoice: InvoiceData | null;
}

/** The group's status is the best status of its files: one parsed file makes the whole mail parsed. */
const statusRank: Record<ProcessingStatus, number> = { Parsed: 0, Covered: 1, NeedsTemplate: 2, ParseFailed: 3, NeedsOcr: 4, New: 5 };

/** What a person wants to see first: the invoice document, not the XML or the mail around it. */
const viewRank: Record<DocumentKind, number> = { Pdf: 0, Image: 1, Html: 2, EInvoiceXml: 3, MailBody: 4, Unknown: 5 };

/** Which parsed file to trust for the figures: structured e-invoice data beats text extraction. */
const dataRank: Record<DocumentKind, number> = { EInvoiceXml: 0, Pdf: 1, Image: 2, Html: 3, MailBody: 4, Unknown: 5 };

export function groupDocuments(items: DocumentItem[]): DocumentGroup[] {
  const byGroup = new Map<string, DocumentItem[]>();
  for (const item of items) {
    const list = byGroup.get(item.groupId);
    if (list) list.push(item);
    else byGroup.set(item.groupId, [item]);
  }

  // Map keeps insertion order, so groups stay in the API's newest-first order.
  return [...byGroup.entries()].map(([id, docs]) => {
    const documents = [...docs].sort(
      (a, b) =>
        Number(a.status !== 'Parsed') - Number(b.status !== 'Parsed') ||
        viewRank[a.kind] - viewRank[b.kind] ||
        a.fileName.localeCompare(b.fileName),
    );
    const parsed = docs.filter((d) => d.invoice).sort((a, b) => dataRank[a.kind] - dataRank[b.kind]);
    const first = documents[0];
    return {
      id,
      documents,
      status: docs.map((d) => d.status).sort((a, b) => statusRank[a] - statusRank[b])[0],
      sender: first.sender,
      subject: first.subject,
      sourceType: first.sourceType,
      receivedAt: first.receivedAt,
      invoice: parsed[0]?.invoice ?? null,
    };
  });
}
