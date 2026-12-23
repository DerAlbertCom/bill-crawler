import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import {
  CollectRule,
  DocumentItem,
  DocumentSearch,
  DocumentSearchResult,
  DocumentType,
  LearnResult,
  MarkNotInvoiceResult,
  NotInvoiceRule,
  ProcessingStatus,
  RuleConditions,
} from '../../shared/models';

@Injectable({ providedIn: 'root' })
export class DocumentsApi {
  private readonly http = inject(HttpClient);

  list(status?: ProcessingStatus) {
    const params = status ? new HttpParams().set('status', status) : undefined;
    return this.http.get<DocumentItem[]>('/api/documents', { params });
  }

  /** One row per mail, filtered and paged on the server. */
  search(search: DocumentSearch) {
    let params = new HttpParams();
    for (const [key, value] of Object.entries(search)) {
      if (value != null && value !== '') params = params.set(key, String(value));
    }
    return this.http.get<DocumentSearchResult>('/api/documents/search', { params });
  }

  fileUrl(id: string) {
    return `/api/documents/file/${id.split('/').map(encodeURIComponent).join('/')}`;
  }

  process(reprocess = false) {
    return this.http.post<unknown[]>('/api/documents/process', { reprocess });
  }

  import(file: File) {
    const form = new FormData();
    form.append('file', file);
    return this.http.post<{ id: string }>('/api/documents/import', form);
  }

  learnTemplate(documentId: string, hint?: string) {
    return this.http.post<LearnResult>('/api/templates/learn', { documentId, hint: hint || null });
  }

  /** Marks the whole mail of this document; with a rule, future mails like it too. */
  markNotInvoice(documentId: string, rule: RuleConditions | null) {
    return this.http.post<MarkNotInvoiceResult>('/api/documents/not-invoice', { documentId, rule });
  }

  /** Takes back "not an invoice" (or overrules a rule) for the whole mail; process afterwards. */
  markInvoice(documentId: string) {
    return this.http.post<{ reset: number }>('/api/documents/invoice', { documentId });
  }

  rules() {
    return this.http.get<NotInvoiceRule[]>('/api/rules');
  }

  deleteRule(id: string) {
    return this.http.delete<{ reset: number }>(`/api/rules/${encodeURIComponent(id)}`);
  }

  /** Adds a not-an-invoice rule by hand; it marks the matching stored mails that have no invoice yet. */
  addRule(rule: RuleConditions) {
    return this.http.post<{ rule: NotInvoiceRule; marked: number }>('/api/rules', rule);
  }

  /** Changes a rule's conditions (the id stays); process afterwards, so the files it no longer marks are read again. */
  updateRule(id: string, rule: RuleConditions) {
    return this.http.put<{ rule: NotInvoiceRule; reset: number; marked: number }>(`/api/rules/${encodeURIComponent(id)}`, rule);
  }

  updateCollectRule(id: string, rule: RuleConditions & { documentType: DocumentType | null }) {
    return this.http.put<CollectRule>(`/api/rules/collect/${encodeURIComponent(id)}`, rule);
  }

  collectRules() {
    return this.http.get<CollectRule[]>('/api/rules/collect');
  }

  addCollectRule(rule: RuleConditions & { documentType: DocumentType | null }) {
    return this.http.post<CollectRule>('/api/rules/collect', rule);
  }

  deleteCollectRule(id: string) {
    return this.http.delete<void>(`/api/rules/collect/${encodeURIComponent(id)}`);
  }
}
