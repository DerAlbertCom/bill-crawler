import { Component, ElementRef, effect, input, linkedSignal, output, viewChild } from '@angular/core';
import { RuleConditions } from '../../shared/models';
import { DocumentGroup } from './document-groups';

type Scope = 'mail' | 'sender' | 'domain';

/** Result of the dialog: null rule = only this mail. */
export interface NotInvoiceChoice {
  group: DocumentGroup;
  rule: RuleConditions | null;
}

/** Asks how far "not an invoice" reaches: this mail only, or a rule for future mails from the sender or domain. */
@Component({
  selector: 'app-not-invoice-dialog',
  template: `
    <dialog #dialog (close)="closed.emit()">
      @if (group(); as g) {
        <form method="dialog" (submit)="submit($event, g)">
          <h3>Not an invoice</h3>
          <p class="muted">{{ g.sender ?? g.sourceType }} · {{ g.subject }}</p>

          <label class="option">
            <input type="radio" name="scope" value="mail" [checked]="scope() === 'mail'" (change)="scope.set('mail')" />
            Only this mail
          </label>
          @if (g.sender) {
            <label class="option">
              <input type="radio" name="scope" value="sender" [checked]="scope() === 'sender'" (change)="scope.set('sender')" />
              Also future mails from <strong>{{ g.sender }}</strong>
            </label>
            <label class="option">
              <input type="radio" name="scope" value="domain" [checked]="scope() === 'domain'" (change)="scope.set('domain')" />
              Also future mails from the domain
              <input type="text" class="inline" [value]="domain()" (input)="domain.set(value($event))"
                     (focus)="scope.set('domain')" aria-label="Sender domain" />
            </label>
            <p class="hint muted">Subdomains are included. A shorter domain (e.g. the main domain) reaches further, and may also catch real invoices.</p>
          }

          @if (scope() !== 'mail') {
            <label class="option">
              <input type="checkbox" [checked]="useSubject()" (change)="useSubject.set(checked($event))" />
              Only when the subject contains
            </label>
            <input type="text" class="wide" [value]="subject()" [disabled]="!useSubject()" (input)="subject.set(value($event))"
                   aria-label="Subject text" />
          }

          <p class="hint muted">Mails with an e-invoice (ZUGFeRD / XRechnung) are always read as invoices. Rules are listed under Rules.</p>
          <footer>
            <button type="button" class="secondary" (click)="close()">Cancel</button>
            <button type="submit">Mark as not an invoice</button>
          </footer>
        </form>
      }
    </dialog>
  `,
  styles: `
    dialog { width: min(560px, 95vw); border: 1px solid var(--border); border-radius: 8px; padding: 1.25rem 1.5rem;
             box-shadow: 0 20px 50px rgb(15 23 42 / 0.3); &::backdrop { background: rgb(15 23 42 / 0.5); } }
    h3 { margin: 0 0 0.25rem; }
    .option { display: flex; align-items: center; gap: 0.5rem; margin: 0.6rem 0; flex-wrap: wrap; }
    input[type='text'] { font: inherit; padding: 0.25rem 0.4rem; border: 1px solid var(--border); border-radius: 4px; }
    .inline { width: 14rem; }
    .wide { width: 100%; box-sizing: border-box; }
    .hint { font-size: 0.8rem; margin: 0.25rem 0 0.5rem 1.6rem; }
    footer { display: flex; justify-content: flex-end; gap: 0.5rem; margin-top: 1rem; }
  `,
})
export class NotInvoiceDialog {
  private readonly dialog = viewChild.required<ElementRef<HTMLDialogElement>>('dialog');

  /** The mail to mark; null keeps the dialog closed. */
  readonly group = input<DocumentGroup | null>(null);
  readonly closed = output<void>();
  readonly confirmed = output<NotInvoiceChoice>();

  /** Defaults to the narrowest rule that still recognizes the same newsletter next time. */
  protected readonly scope = linkedSignal<Scope>(() => (this.group()?.sender ? 'sender' : 'mail'));
  protected readonly domain = linkedSignal(() => domainOf(this.group()?.sender));
  protected readonly useSubject = linkedSignal<DocumentGroup | null, boolean>({ source: this.group, computation: () => false });
  protected readonly subject = linkedSignal(() => this.group()?.subject ?? '');

  constructor() {
    effect(() => {
      const dialog = this.dialog().nativeElement;
      if (this.group() && !dialog.open) dialog.showModal();
      else if (!this.group() && dialog.open) dialog.close();
    });
  }

  protected submit(event: Event, group: DocumentGroup) {
    event.preventDefault();
    const scope = this.scope();
    const rule: RuleConditions | null =
      scope === 'mail'
        ? null
        : {
            sender: scope === 'sender' ? group.sender : null,
            senderDomain: scope === 'domain' ? this.domain().trim() || null : null,
            subjectContains: this.useSubject() ? this.subject().trim() || null : null,
          };
    this.confirmed.emit({ group, rule });
    this.close();
  }

  protected close() {
    this.dialog().nativeElement.close();
  }

  protected value(event: Event) {
    return (event.target as HTMLInputElement).value;
  }

  protected checked(event: Event) {
    return (event.target as HTMLInputElement).checked;
  }
}

function domainOf(sender: string | null | undefined) {
  const at = sender?.lastIndexOf('@') ?? -1;
  return sender && at >= 0 ? sender.slice(at + 1).toLowerCase() : '';
}
