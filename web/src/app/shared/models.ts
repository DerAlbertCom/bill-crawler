/** Mirrors the API contracts of BillCrawler.Core. */

/**
 * Covered: not parsed itself, but another file of the same mail provided the invoice.
 * NotInvoice: marked by the user or by a not-an-invoice rule (newsletter, shipping notice, …).
 */
export type ProcessingStatus =
  'New' | 'Parsed' | 'NeedsTemplate' | 'NeedsOcr' | 'ParseFailed' | 'Covered' | 'NotInvoice';

/** A decision the user made; processing keeps it. */
export type UserMark = 'NotInvoice' | 'Invoice';

export type DocumentKind = 'Pdf' | 'Image' | 'MailBody' | 'Html' | 'EInvoiceXml' | 'Unknown';

/** All are handled like invoices; a statement is an overview of charges over a period (monthly parking list). */
export type DocumentType = 'Invoice' | 'Receipt' | 'Statement';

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
  /** Null: an invoice. */
  documentType?: DocumentType | null;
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
  /** The not-an-invoice rule that set NotInvoice. */
  ruleId: string | null;
  mark: UserMark | null;
  /** The mailbox folder the mail was in when last fetched. */
  folder?: string | null;
  /** The file's own item when it was joined into this entry (a PayPal receipt in the vendor's invoice mail). */
  joinedFrom?: string | null;
}

/** All files of one source item (a mail and its attachments), counted as one invoice. Grouped by the API. */
export interface DocumentGroup {
  id: string;
  /** Viewing order: the invoice first, the mail body last. */
  documents: DocumentItem[];
  /** The best status of its files: one parsed file makes the whole mail parsed. */
  status: ProcessingStatus;
  sender: string | null;
  subject: string | null;
  sourceType: string;
  receivedAt: string | null;
  invoice: InvoiceData | null;
  /** The rule that marked the mail as not an invoice, if a rule did. */
  ruleId: string | null;
  mark: UserMark | null;
  /** The mailbox folder the mail was in when last fetched; null for older mails until a fetch passes them again. */
  folder: string | null;
}

export interface DocumentSearch {
  q?: string | null;
  /** Null: everything except NotInvoice. */
  status?: ProcessingStatus | null;
  /** ISO instants: received on or after / before. */
  from?: string | null;
  before?: string | null;
  source?: string | null;
  page?: number;
  pageSize?: number;
}

export interface DocumentSearchResult {
  items: DocumentGroup[];
  /** Matching mails over all pages. */
  total: number;
  page: number;
  pageSize: number;
  /** Matches per status, ignoring the status filter. */
  statusCounts: { status: ProcessingStatus; count: number }[];
  /** Gross sum of the matching invoices per currency. */
  totals: { currency: string; gross: number }[];
}

/** All set conditions must match; the domain includes its subdomains. */
export interface RuleConditions {
  sender: string | null;
  senderDomain: string | null;
  subjectContains: string | null;
}

export interface NotInvoiceRule extends RuleConditions {
  id: string;
  createdAt: string;
  learnedFrom: string | null;
}

/** Collects mails the invoice keywords miss. Needs a sender or a sender domain. */
export interface CollectRule extends RuleConditions {
  id: string;
  documentType: DocumentType | null;
  createdAt: string;
}

export interface MarkNotInvoiceResult {
  marked: number;
  rule: NotInvoiceRule | null;
  alsoMatched: number;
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

/** The background mail fetch, as GET /api/mail/fetch/job reports it. */
export interface MailFetchJob {
  state: 'Running' | 'Completed' | 'Cancelled' | 'Failed';
  /** portals: downloading the invoices linked in the new mails (portals without login, e.g. Paddle). */
  phase: 'fetching' | 'portals' | 'processing';
  newMailOnly: boolean;
  since: string | null;
  startedAt: string;
  finishedAt: string | null;
  scanned: number;
  saved: number;
  alreadyStored: number;
  /** How far the scan has come (mails are scanned oldest first). */
  scannedThrough: string | null;
  /** 0–1, estimated from the time span scanned. */
  progress: number;
  error: string | null;
  /** Mails left out because they are in Deleted Items, Junk or another skipped folder. */
  skippedInFolders: number;
  /** Invoices downloaded from links in the new mails (portals without login). */
  fromPortals: number;
  /** Set when the run only reads the mails of one collect rule's sender. */
  collectRuleId?: string | null;
}

/** Every mail received before `scannedThrough` has been looked at; new mail is fetched from there. */
export interface MailFetchState {
  scannedThrough: string;
  updatedAt: string;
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
  const e = error as {
    status?: number;
    error?: { title?: string; detail?: string };
    message?: string;
  };
  if (e?.status === 0)
    return 'The API is not reachable. Is BillCrawler.Api running (dotnet run --project src/BillCrawler.Api)?';
  if (e?.status === 504) return 'The API did not answer in time (proxy timeout).';
  return e?.error?.title ?? e?.error?.detail ?? e?.message ?? 'Unknown error';
}

export type PortalJobState = 'Running' | 'WaitingForCode' | 'Completed' | 'Cancelled' | 'Failed';

/** A background portal run: login only, or login + download + processing. */
export interface PortalJob {
  portal: string;
  state: PortalJobState;
  phase: 'login' | 'downloading' | 'processing';
  loginOnly: boolean;
  since: string | null;
  startedAt: string;
  finishedAt: string | null;
  saved: number;
  /** What the portal said when it asked for the one-time code (e.g. where the SMS went). */
  codePrompt: string | null;
  error: string | null;
  /** What to do elsewhere while the run waits, e.g. the number to type into an authenticator app. */
  notice: string | null;
}

export interface PortalInfo {
  name: string;
  /** False: the invoices open without an account (links in the vendor's mails), no credentials or login needed. */
  needsLogin: boolean;
  hasCredentials: boolean;
  /** When the browser session (login) was last saved; null: never logged in. */
  sessionSavedAt: string | null;
  job: PortalJob | null;
  /** Mails from the vendor (last year) without an invoice file and not marked "not an invoice": invoices still on the portal. */
  mailsWithoutInvoice: number;
  oldestMailWithoutInvoice: string | null;
}
