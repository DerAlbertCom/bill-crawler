/** Mirrors the API contracts of BillCrawler.Core. */

/** Covered: not parsed itself, but another file of the same mail provided the invoice. */
export type ProcessingStatus = 'New' | 'Parsed' | 'NeedsTemplate' | 'NeedsOcr' | 'ParseFailed' | 'Covered';

export type DocumentKind = 'Pdf' | 'Image' | 'MailBody' | 'Html' | 'EInvoiceXml' | 'Unknown';

export interface InvoiceData {
  vendorName: string | null;
  invoiceNumber: string | null;
  invoiceDate: string | null;
  dueDate: string | null;
  netAmount: number | null;
  taxAmount: number | null;
  grossAmount: number | null;
  currency: string | null;
  customerNumber: string | null;
  origin: string | null;
}

export interface DocumentItem {
  id: string;
  /** Same for all files of one source item, e.g. a mail with its attachments and body. */
  groupId: string;
  fileName: string;
  kind: DocumentKind;
  sourceType: string;
  sender: string | null;
  subject: string | null;
  receivedAt: string | null;
  status: ProcessingStatus;
  templateId: string | null;
  invoice: InvoiceData | null;
}

export interface FieldRule {
  pattern: string | null;
  constant: string | null;
  type: 'Text' | 'Date' | 'Decimal';
  dateFormat: string | null;
  culture: string | null;
  pick: 'First' | 'Last';
}

export interface ParsingTemplate {
  id: string;
  vendorName: string;
  version: number;
  createdAt: string;
  createdBy: string;
  learnedFrom: string | null;
  match: { requiredText: string[]; senderDomains: string[] };
  fields: Record<string, FieldRule | null>;
}

export interface FetchResult {
  scanned: number;
  candidates: number;
  saved: number;
  alreadyStored: number;
}

export interface LearnResult {
  success: boolean;
  template: ParsingTemplate | null;
  invoice: InvoiceData | null;
  attempts: number;
  problems: string[];
  model: string;
}

/** Reads the title of an RFC 7807 problem response, falling back to the HTTP message. */
export function errorMessage(error: unknown): string {
  const e = error as { status?: number; error?: { title?: string; detail?: string }; message?: string };
  if (e?.status === 0) return 'The API is not reachable. Is BillCrawler.Api running (dotnet run --project src/BillCrawler.Api)?';
  if (e?.status === 504) return 'The API did not answer in time (proxy timeout).';
  return e?.error?.title ?? e?.error?.detail ?? e?.message ?? 'Unknown error';
}
