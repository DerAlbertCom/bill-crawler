import {
  Component,
  ElementRef,
  effect,
  input,
  linkedSignal,
  output,
  viewChild,
} from '@angular/core';
import { CollectRule, DocumentType, NotInvoiceRule, RuleConditions } from '../../shared/models';

/** What the dialog edits: a collect or not-an-invoice rule, an existing one or (rule null) a new one. */
export interface RuleDialogRequest {
  kind: 'collect' | 'notInvoice';
  rule: CollectRule | NotInvoiceRule | null;
}

export interface RuleDialogResult extends RuleConditions {
  /** Only for collect rules. */
  documentType: DocumentType | null;
}

/**
 * Adds or edits a rule. The page saves it and closes the dialog by clearing the request; on an error the dialog stays
 * open with the message, so nothing typed is lost.
 */
@Component({
  selector: 'app-rule-dialog',
  template: `
    <dialog #dialog (close)="closed.emit()">
      @if (request(); as r) {
        <form (submit)="submit($event)">
          <h3>
            {{ r.rule ? 'Edit' : 'New' }}
            {{ r.kind === 'collect' ? 'collect rule' : 'not-an-invoice rule' }}
          </h3>
          <p class="muted">
            @if (r.kind === 'collect') {
              Collects mails from this sender (or domain) although no invoice word matches. Every
              field that is set must match.
            } @else {
              Marks matching mails as not an invoice. Every field that is set must match; mails it
              no longer matches are processed again.
            }
          </p>

          <label
            >Sender domain <span class="muted">(subdomains match too)</span>
            <input
              type="text"
              [value]="senderDomain()"
              (input)="senderDomain.set(value($event))"
              [placeholder]="r.kind === 'collect' ? 'q-park.com' : 'newsletter.example.de'"
            />
          </label>
          <label
            >Sender address <span class="muted">(exact)</span>
            <input
              type="text"
              [value]="sender()"
              (input)="sender.set(value($event))"
              [placeholder]="r.kind === 'collect' ? 'noreply@q-park.com' : 'news@example.de'"
            />
          </label>
          <label
            >Subject contains <span class="muted">(optional)</span>
            <input
              type="text"
              [value]="subject()"
              (input)="subject.set(value($event))"
              [placeholder]="r.kind === 'collect' ? 'Übersicht der Parkvorgänge' : 'Newsletter'"
            />
          </label>
          @if (r.kind === 'collect') {
            <label
              >The mails bring
              <select (change)="documentType.set(value($event))">
                <option value="" [selected]="!documentType()">unknown</option>
                <option value="Statement" [selected]="documentType() === 'Statement'">
                  a statement (overview of a period)
                </option>
                <option value="Invoice" [selected]="documentType() === 'Invoice'">
                  an invoice
                </option>
                <option value="Receipt" [selected]="documentType() === 'Receipt'">a receipt</option>
              </select>
            </label>
          }

          @if (error(); as e) {
            <p class="notice error">{{ e }}</p>
          }
          <footer>
            <button type="button" class="secondary" (click)="close()" [disabled]="busy()">
              Cancel
            </button>
            <button type="submit" [disabled]="busy() || !valid()">
              {{ r.rule ? 'Save' : 'Add rule' }}
            </button>
          </footer>
        </form>
      }
    </dialog>
  `,
  styles: `
    dialog {
      width: min(520px, 95vw);
      border: 1px solid var(--border);
      border-radius: 8px;
      padding: 1.25rem 1.5rem;
      box-shadow: 0 20px 50px rgb(15 23 42 / 0.3);
      &::backdrop {
        background: rgb(15 23 42 / 0.5);
      }
    }
    h3 {
      margin: 0 0 0.25rem;
    }
    p.muted {
      font-size: 0.85rem;
      margin: 0 0 0.75rem;
    }
    label {
      display: flex;
      flex-direction: column;
      gap: 0.2rem;
      margin: 0.6rem 0;
      font-size: 0.9rem;
    }
    input,
    select {
      font: inherit;
      padding: 0.3rem 0.45rem;
      border: 1px solid var(--border);
      border-radius: 4px;
    }
    footer {
      display: flex;
      justify-content: flex-end;
      gap: 0.5rem;
      margin-top: 1rem;
    }
  `,
})
export class RuleDialog {
  private readonly dialog = viewChild.required<ElementRef<HTMLDialogElement>>('dialog');

  /** Null keeps the dialog closed. */
  readonly request = input<RuleDialogRequest | null>(null);
  readonly busy = input(false);
  readonly error = input<string | null>(null);
  readonly closed = output<void>();
  readonly confirmed = output<RuleDialogResult>();

  protected readonly sender = linkedSignal(() => this.request()?.rule?.sender ?? '');
  protected readonly senderDomain = linkedSignal(() => this.request()?.rule?.senderDomain ?? '');
  protected readonly subject = linkedSignal(() => this.request()?.rule?.subjectContains ?? '');
  protected readonly documentType = linkedSignal<string>(() => {
    const rule = this.request()?.rule;
    return (rule && 'documentType' in rule ? rule.documentType : null) ?? '';
  });

  /** A collect rule needs a sender or domain (a subject alone would act for every sender); other rules any field. */
  protected valid() {
    const who = this.sender().trim() || this.senderDomain().trim();
    return this.request()?.kind === 'collect' ? !!who : !!(who || this.subject().trim());
  }

  constructor() {
    effect(() => {
      const dialog = this.dialog().nativeElement;
      if (this.request() && !dialog.open) dialog.showModal();
      else if (!this.request() && dialog.open) dialog.close();
    });
  }

  protected submit(event: Event) {
    event.preventDefault();
    this.confirmed.emit({
      sender: this.sender().trim() || null,
      senderDomain: this.senderDomain().trim() || null,
      subjectContains: this.subject().trim() || null,
      documentType: (this.documentType() || null) as DocumentType | null,
    });
  }

  protected close() {
    this.dialog().nativeElement.close();
  }

  protected value(event: Event) {
    return (event.target as HTMLInputElement | HTMLSelectElement).value;
  }
}
