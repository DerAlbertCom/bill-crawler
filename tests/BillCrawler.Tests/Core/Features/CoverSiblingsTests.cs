using BillCrawler.Core.Features.Documents.ProcessDocuments;
using BillCrawler.Core.Shared.Storage;

namespace BillCrawler.Tests.Core.Features;

public class CoverSiblingsTests
{
    private static readonly SourceInfo Mail = new("mail", "AAMk-1", "billing@stripe.com", "Your receipt", DateTimeOffset.Parse("2026-12-18T10:00:00Z"));

    private static CollectedDocument Doc(string fileName, DocumentKind kind) =>
        new($"folder/{fileName}", $"/data/folder/{fileName}", fileName, "application/pdf", kind, Mail);

    [Fact]
    public void Covers_unparsed_siblings_of_a_parsed_file()
    {
        var invoice = Doc("Invoice.pdf", DocumentKind.Pdf);
        var receipt = Doc("Receipt.pdf", DocumentKind.Pdf);
        var body = Doc("message.mail.html", DocumentKind.MailBody);

        var covered = ProcessDocuments.Handler.ToCover(
        [
            (receipt, ProcessingStatus.NeedsTemplate),
            (invoice, ProcessingStatus.Parsed),
            (body, ProcessingStatus.New),
        ]).ToList();

        Assert.Equal([receipt, body], covered.Select(c => c.Doc));
        Assert.All(covered, c => Assert.Same(invoice, c.InvoiceFile));
    }

    [Fact]
    public void Leaves_a_mail_without_a_parsed_file_alone() =>
        Assert.Empty(ProcessDocuments.Handler.ToCover(
        [
            (Doc("Invoice.pdf", DocumentKind.Pdf), ProcessingStatus.NeedsTemplate),
            (Doc("message.mail.html", DocumentKind.MailBody), ProcessingStatus.New),
        ]));

    [Fact]
    public void Does_not_cover_files_twice() =>
        Assert.Empty(ProcessDocuments.Handler.ToCover(
        [
            (Doc("Invoice.pdf", DocumentKind.Pdf), ProcessingStatus.Parsed),
            (Doc("message.mail.html", DocumentKind.MailBody), ProcessingStatus.Covered),
        ]));
}
