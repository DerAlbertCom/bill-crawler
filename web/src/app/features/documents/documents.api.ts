import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { DocumentItem, FetchResult, LearnResult, ProcessingStatus } from '../../shared/models';

@Injectable({ providedIn: 'root' })
export class DocumentsApi {
  private readonly http = inject(HttpClient);

  list(status?: ProcessingStatus) {
    const params = status ? new HttpParams().set('status', status) : undefined;
    return this.http.get<DocumentItem[]>('/api/documents', { params });
  }

  fileUrl(id: string) {
    return `/api/documents/file/${id.split('/').map(encodeURIComponent).join('/')}`;
  }

  fetchMail() {
    return this.http.post<FetchResult>('/api/mail/fetch', {});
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
}
