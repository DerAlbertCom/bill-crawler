using BillCrawler.Core.Features.Mail;
using static BillCrawler.Core.Features.Mail.FetchInvoices.FetchInvoices;

namespace BillCrawler.Tests.Core.Features;

public class InvoiceMailRulesTests
{
    private static readonly string[] Keywords = new MailFetchOptions().Keywords.ToArray();

    private static MailSummary Mail(string subject, string preview = "") =>
        new("id", null, "billing@vendor.de", subject, preview, DateTimeOffset.UtcNow, HasAttachments: true);

    [Theory]
    [InlineData("Ihre Rechnung für November", true)]
    [InlineData("Your invoice #123", true)]
    [InlineData("Newsletter Dezember", false)]
    [InlineData("Ihre Monatsrechnung", true)]
    [InlineData("Votre nouvelle facture Bip&Go est disponible", true)]
    [InlineData("Facture n° 12", true)]
    [InlineData("Détail d'une facture", true)]
    [InlineData("Phone manufacturers are in trouble", false)]
    [InlineData("A manufacturer's facture", true)]
    public void Subject_keywords_make_a_candidate(string subject, bool expected) =>
        InvoiceMailRules.IsCandidate(Keywords, Mail(subject), []).Should().Be(expected);

    [Fact]
    public void Attachment_name_or_xml_makes_a_candidate()
    {
        InvoiceMailRules.IsCandidate(Keywords, Mail("Dokumente"), [new("a", "Rechnung_2026_11.pdf", "application/pdf", 50_000, false)]).Should().BeTrue();
        InvoiceMailRules.IsCandidate(Keywords, Mail("Dokumente"), [new("a", "4711.xml", "application/xml", 5_000, false)]).Should().BeTrue();
        InvoiceMailRules.IsCandidate(Keywords, Mail("Dokumente"), [new("a", "AGB.pdf", "application/pdf", 50_000, false)]).Should().BeFalse();
    }

    [Fact]
    public void The_header_alone_decides_for_subject_and_preview_keywords()
    {
        InvoiceMailRules.IsHeaderCandidate(Keywords, Mail("Dokumente", "anbei Ihre Rechnung")).Should().BeTrue();
        InvoiceMailRules.IsHeaderCandidate(Keywords, Mail("Dokumente")).Should().BeFalse();
    }

    [Theory]
    [InlineData("rechnung.pdf", "application/pdf", 1_000, false, true)]
    [InlineData("xrechnung.xml", "application/xml", 1_000, false, true)]
    [InlineData("scan.jpg", "image/jpeg", 300_000, false, true)]
    [InlineData("logo.png", "image/png", 4_000, false, false)]
    [InlineData("photo.jpg", "image/jpeg", 300_000, true, false)]
    [InlineData("agb.docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document", 30_000, false, false)]
    public void Invoice_attachments_are_recognized(string name, string type, long size, bool inline, bool expected) =>
        InvoiceMailRules.IsInvoiceAttachment(new("a", name, type, size, inline)).Should().Be(expected);
}
