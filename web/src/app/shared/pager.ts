import { Component, computed, input, output } from '@angular/core';

/** "21–40 of 312" with previous / next and a few page numbers; the page itself is loaded by the parent from the server. */
@Component({
  selector: 'app-pager',
  template: `
    @if (total() > 0) {
      <nav class="pager" aria-label="Pages">
        <span class="muted">{{ first() }}–{{ last() }} of {{ total() }}</span>
        @if (pages() > 1) {
          <button class="small secondary" [disabled]="page() <= 1 || disabled()" (click)="pageChange.emit(page() - 1)">‹ Previous</button>
          @for (p of numbers(); track $index) {
            @if (p === null) {
              <span class="muted">…</span>
            } @else {
              <button class="small" [class.secondary]="p !== page()" [disabled]="disabled()" (click)="pageChange.emit(p)"
                      [attr.aria-current]="p === page() ? 'page' : null">{{ p }}</button>
            }
          }
          <button class="small secondary" [disabled]="page() >= pages() || disabled()" (click)="pageChange.emit(page() + 1)">Next ›</button>
        }
      </nav>
    }
  `,
  styles: `
    .pager { display: flex; align-items: center; gap: 0.35rem; flex-wrap: wrap; margin: 0.75rem 0; }
    .pager > span:first-child { margin-right: 0.5rem; }
  `,
})
export class Pager {
  /** 1-based. */
  readonly page = input.required<number>();
  readonly pageSize = input.required<number>();
  readonly total = input.required<number>();
  readonly disabled = input(false);
  readonly pageChange = output<number>();

  protected readonly pages = computed(() => Math.max(1, Math.ceil(this.total() / this.pageSize())));
  protected readonly first = computed(() => (this.page() - 1) * this.pageSize() + 1);
  protected readonly last = computed(() => Math.min(this.total(), this.page() * this.pageSize()));

  /** First, last and the pages around the current one; null marks a gap. */
  protected readonly numbers = computed(() => {
    const count = this.pages();
    const current = this.page();
    const wanted = [...new Set([1, count, current - 2, current - 1, current, current + 1, current + 2])]
      .filter((p) => p >= 1 && p <= count)
      .sort((a, b) => a - b);
    const result: (number | null)[] = [];
    for (const p of wanted) {
      if (result.length && p - (result[result.length - 1] as number) > 1) result.push(null);
      result.push(p);
    }
    return result;
  });
}
