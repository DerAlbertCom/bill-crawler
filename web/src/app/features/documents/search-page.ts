import { Component, computed, effect, inject, signal } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Params, Router } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { DocumentSearch, DocumentSearchResult, ProcessingStatus } from '../../shared/models';
import { Pager } from '../../shared/pager';
import { DocumentActions, localDayStart } from './document-actions';
import { DocumentTable } from './document-table';
import { DocumentsApi } from './documents.api';

const PAGE_SIZE = 50;
const STATUSES: ProcessingStatus[] = ['Parsed', 'NeedsTemplate', 'ParseFailed', 'NeedsOcr', 'New', 'Covered', 'NotInvoice'];

/** The filters as they stand in the URL, so a search can be bookmarked and the back button works. */
interface Filters {
  q: string;
  status: ProcessingStatus | null;
  /** `yyyy-MM-dd`, both inclusive. */
  from: string;
  to: string;
  source: string;
  page: number;
}

/** Search and filter all documents, one row per mail, paged on the server. */
@Component({
  selector: 'app-search-page',
  imports: [DocumentTable, Pager],
  providers: [DocumentActions],
  templateUrl: './search-page.html',
  styles: `
    .search { display: flex; gap: 0.5rem; flex-wrap: wrap; align-items: end; margin: 1rem 0 0; }
    .search label { display: flex; flex-direction: column; gap: 0.2rem; font-size: 0.8rem; color: var(--muted); }
    .search .text { flex: 1 1 18rem; }
    .search .text input { width: 100%; box-sizing: border-box; }
  `,
})
export class SearchPage {
  private readonly api = inject(DocumentsApi);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  protected readonly actions = inject(DocumentActions);

  protected readonly statuses = STATUSES;
  protected readonly sources = [
    { value: '', label: 'All sources' },
    { value: 'mail', label: 'Mail' },
    { value: 'import', label: 'Imported' },
    { value: 'portal', label: 'Portal' },
  ];

  private readonly params = toSignal(this.route.queryParams, { initialValue: {} as Params });
  protected readonly filters = computed<Filters>(() => {
    const p = this.params();
    const status = STATUSES.find((s) => s === p['status']) ?? null;
    return { q: p['q'] ?? '', status, from: p['from'] ?? '', to: p['to'] ?? '', source: p['source'] ?? '', page: Math.max(1, Number(p['page']) || 1) };
  });

  /** The text box, applied on Enter / Search so typing does not query on every key. */
  protected readonly text = signal('');
  protected readonly result = signal<DocumentSearchResult | null>(null);

  protected readonly counts = computed(() => new Map(this.result()?.statusCounts.map((c) => [c.status, c.count]) ?? []));
  protected readonly allCount = computed(() =>
    (this.result()?.statusCounts ?? []).filter((c) => c.status !== 'NotInvoice').reduce((sum, c) => sum + c.count, 0),
  );
  protected readonly hasFilters = computed(() => {
    const f = this.filters();
    return !!(f.q || f.status || f.from || f.to || f.source);
  });

  constructor() {
    this.actions.reload = () => this.load(this.filters());
    effect(() => {
      const f = this.filters();
      this.text.set(f.q);
      void this.actions.run('Searching', () => this.load(f), true);
    });
  }

  protected search(event: Event) {
    event.preventDefault();
    this.navigate({ q: this.text().trim() });
  }

  /** Any filter change goes back to page 1. */
  protected navigate(change: Partial<Filters>) {
    const next = { ...this.filters(), page: 1, ...change };
    const queryParams: Params = {
      q: next.q || null,
      status: next.status,
      from: next.from || null,
      to: next.to || null,
      source: next.source || null,
      page: next.page > 1 ? next.page : null,
    };
    void this.router.navigate([], { relativeTo: this.route, queryParams });
  }

  protected reset() {
    this.text.set('');
    void this.router.navigate([], { relativeTo: this.route, queryParams: {} });
  }

  protected value(event: Event) {
    return (event.target as HTMLInputElement | HTMLSelectElement).value;
  }

  private async load(f: Filters) {
    const search: DocumentSearch = {
      q: f.q,
      status: f.status,
      from: f.from ? localDayStart(f.from) : null,
      before: f.to ? localDayStart(f.to, 1) : null,
      source: f.source,
      page: f.page,
      pageSize: PAGE_SIZE,
    };
    this.result.set(await firstValueFrom(this.api.search(search)));
  }
}
