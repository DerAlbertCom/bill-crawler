import { DatePipe } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import { Component, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { ParsingTemplate, errorMessage } from '../../shared/models';

@Component({
  selector: 'app-templates-page',
  imports: [DatePipe],
  template: `
    <h2>Parsing templates</h2>
    <p class="muted">
      Deterministic rules, written once by the AI and applied without it. Stored as JSON in the
      <code>templates</code> folder of the data directory, so they can be reviewed and edited by hand.
    </p>
    @if (error(); as e) {
      <p class="notice error">{{ e }}</p>
    }
    @for (t of templates(); track t.id) {
      <details class="card">
        <summary>
          <strong>{{ t.vendorName }}</strong>
          <span class="muted">{{ t.id }} · v{{ t.version }} · {{ t.createdBy }} · {{ t.createdAt | date: 'dd.MM.yyyy' }}</span>
        </summary>
        <p><strong>Match:</strong> {{ t.match.requiredText.join(' + ') }}
          @if (t.match.senderDomains.length) { (from {{ t.match.senderDomains.join(', ') }}) }
        </p>
        <table>
          <thead><tr><th>Field</th><th>Rule</th><th>Type</th></tr></thead>
          <tbody>
            @for (f of fieldNames(t); track f) {
              <tr>
                <td>{{ f }}</td>
                <td><code>{{ t.fields[f]?.pattern ?? '= ' + t.fields[f]?.constant }}</code></td>
                <td>{{ t.fields[f]?.type }} {{ t.fields[f]?.dateFormat ?? '' }} {{ t.fields[f]?.culture ?? '' }}</td>
              </tr>
            }
          </tbody>
        </table>
      </details>
    } @empty {
      <p class="muted">No templates yet. Learn one from a document with status NeedsTemplate.</p>
    }
  `,
  styles: `
    .card { border: 1px solid var(--border); border-radius: 8px; padding: 0.75rem 1rem; margin-bottom: 0.75rem; background: var(--surface); }
    summary { cursor: pointer; display: flex; gap: 1rem; align-items: baseline; }
    code { font-size: 0.8rem; word-break: break-all; }
  `,
})
export class TemplatesPage {
  private readonly http = inject(HttpClient);
  protected readonly templates = signal<ParsingTemplate[]>([]);
  protected readonly error = signal<string | null>(null);

  constructor() {
    firstValueFrom(this.http.get<ParsingTemplate[]>('/api/templates'))
      .then((t) => this.templates.set(t))
      .catch((e) => this.error.set(errorMessage(e)));
  }

  protected fieldNames(t: ParsingTemplate) {
    return Object.keys(t.fields).filter((k) => t.fields[k]);
  }
}
