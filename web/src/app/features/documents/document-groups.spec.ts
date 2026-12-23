import { DocumentItem } from '../../shared/models';
import { groupDocuments } from './document-groups';

function doc(groupId: string, fileName: string, kind: DocumentItem['kind'], status: DocumentItem['status'], gross?: number): DocumentItem {
  return {
    id: `${groupId}/${fileName}`,
    groupId,
    fileName,
    kind,
    sourceType: 'mail',
    sender: 'billing@example.com',
    subject: 'Your invoice',
    receivedAt: '2026-12-14T10:00:00Z',
    status,
    templateId: null,
    ruleId: null,
    mark: null,
    invoice: gross == null ? null : ({ grossAmount: gross, invoiceNumber: `${kind}-${gross}` } as DocumentItem['invoice']),
  };
}

describe('groupDocuments', () => {
  it('makes one group per mail, invoice PDF first and mail body last', () => {
    const groups = groupDocuments([
      doc('a', 'message.mail.html', 'MailBody', 'New'),
      doc('a', 'Rechnung.xml', 'EInvoiceXml', 'Parsed', 20.17),
      doc('a', 'Rechnung.pdf', 'Pdf', 'Parsed', 20.17),
      doc('b', 'message.mail.html', 'MailBody', 'NeedsTemplate'),
    ]);

    expect(groups.map((g) => g.id)).toEqual(['a', 'b']);
    expect(groups[0].documents.map((d) => d.fileName)).toEqual(['Rechnung.pdf', 'Rechnung.xml', 'message.mail.html']);
    expect(groups[0].status).toBe('Parsed');
    expect(groups[0].invoice?.invoiceNumber).toBe('EInvoiceXml-20.17');
    expect(groups[1].status).toBe('NeedsTemplate');
  });

  it('puts a parsed file before an unparsed one of the same kind', () => {
    const [group] = groupDocuments([
      doc('a', 'AGB.pdf', 'Pdf', 'NeedsTemplate'),
      doc('a', 'Invoice.pdf', 'Pdf', 'Parsed', 5),
    ]);

    expect(group.documents[0].fileName).toBe('Invoice.pdf');
  });
});

describe('groupDocuments with not-an-invoice marks', () => {
  it('shows a mail as not an invoice while a rule marked its attachment and the body is unread', () => {
    const pdf = { ...doc('n', 'Angebot.pdf', 'Pdf', 'NotInvoice'), ruleId: 'domain-spiegel-de' };
    const [group] = groupDocuments([doc('n', 'message.mail.html', 'MailBody', 'New'), pdf]);
    expect(group.status).toBe('NotInvoice');
    expect(group.ruleId).toBe('domain-spiegel-de');
  });

  it('keeps a mail with a parsed file parsed', () => {
    const [group] = groupDocuments([
      doc('p', 'message.mail.html', 'MailBody', 'NotInvoice'),
      doc('p', 'Rechnung.xml', 'EInvoiceXml', 'Parsed', 10),
    ]);
    expect(group.status).toBe('Parsed');
  });
});
