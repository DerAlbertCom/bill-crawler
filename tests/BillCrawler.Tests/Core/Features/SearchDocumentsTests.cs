using BillCrawler.Core.Features.Documents.SearchDocuments;
using BillCrawler.Core.Shared.Storage;

namespace BillCrawler.Tests.Core.Features;

public class SearchDocumentsTests
{
    private static readonly DateTimeOffset Day = new(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Makes_one_group_per_mail_invoice_pdf_first_and_mail_body_last()
    {
        var groups = SearchDocuments.GroupFiles([
            File("a", "message.mail.html", DocumentKind.MailBody, ProcessingStatus.New),
            File("a", "Rechnung.xml", DocumentKind.EInvoiceXml, ProcessingStatus.Parsed, 20.17m),
            File("a", "Rechnung.pdf", DocumentKind.Pdf, ProcessingStatus.Parsed, 20.17m),
            File("b", "message.mail.html", DocumentKind.MailBody, ProcessingStatus.NeedsTemplate),
        ]).ToList();

        Assert.Equal(["a", "b"], groups.Select(g => g.Id));
        Assert.Equal(["Rechnung.pdf", "Rechnung.xml", "message.mail.html"], groups[0].Documents.Select(d => d.FileName));
        Assert.Equal(ProcessingStatus.Parsed, groups[0].Status);
        Assert.Equal("EInvoiceXml-20.17", groups[0].Invoice?.InvoiceNumber);
        Assert.Equal(ProcessingStatus.NeedsTemplate, groups[1].Status);
    }

    [Fact]
    public void Puts_a_parsed_file_before_an_unparsed_one_of_the_same_kind()
    {
        var group = SearchDocuments.GroupFiles([
            File("a", "AGB.pdf", DocumentKind.Pdf, ProcessingStatus.NeedsTemplate),
            File("a", "Invoice.pdf", DocumentKind.Pdf, ProcessingStatus.Parsed, 5),
        ]).Single();

        Assert.Equal("Invoice.pdf", group.Documents[0].FileName);
    }

    [Fact]
    public void A_mail_whose_attachment_a_rule_marked_is_not_an_invoice_while_its_body_is_unread()
    {
        var group = SearchDocuments.GroupFiles([
            File("n", "message.mail.html", DocumentKind.MailBody, ProcessingStatus.New),
            File("n", "Angebot.pdf", DocumentKind.Pdf, ProcessingStatus.NotInvoice) with { RuleId = "domain-spiegel-de" },
        ]).Single();

        Assert.Equal(ProcessingStatus.NotInvoice, group.Status);
        Assert.Equal("domain-spiegel-de", group.RuleId);
    }

    [Fact]
    public void A_mail_with_a_parsed_file_stays_parsed()
    {
        var group = SearchDocuments.GroupFiles([
            File("p", "message.mail.html", DocumentKind.MailBody, ProcessingStatus.NotInvoice),
            File("p", "Rechnung.xml", DocumentKind.EInvoiceXml, ProcessingStatus.Parsed, 10),
        ]).Single();

        Assert.Equal(ProcessingStatus.Parsed, group.Status);
    }

    [Fact]
    public async Task Pages_by_mail_newest_first_and_counts_all_matches()
    {
        var store = new MemoryStore();
        for (var i = 0; i < 5; i++)
        {
            store.Add($"m{i}", "billing@vendor.de", $"Rechnung {i}", Day.AddDays(i), ("Rechnung.pdf", ProcessingStatus.Parsed, 10m), ("message.mail.html", ProcessingStatus.Covered, null));
        }
        store.Add("news", "news@shop.de", "Newsletter", Day.AddDays(10), ("message.mail.html", ProcessingStatus.NotInvoice, null));

        var result = await new SearchDocuments.Handler(store).HandleAsync(new SearchDocuments.Query(Page: 2, PageSize: 2), CancellationToken.None);

        Assert.Equal(5, result.Total); // the newsletter only shows under its own status
        Assert.Equal(["mail:m2", "mail:m1"], result.Items.Select(g => g.Id));
        Assert.Equal(2, result.Items[0].Documents.Count);
        Assert.Contains(new SearchDocuments.StatusCount(ProcessingStatus.NotInvoice, 1), result.StatusCounts);
        Assert.Contains(new SearchDocuments.StatusCount(ProcessingStatus.Parsed, 5), result.StatusCounts);
        Assert.Equal([new SearchDocuments.Amount("EUR", 50m)], result.Totals);
    }

    [Fact]
    public async Task Filters_by_words_status_and_date()
    {
        var store = new MemoryStore();
        store.Add("a", "billing@telekom.de", "Ihre Rechnung Dezember", Day, ("Rechnung.pdf", ProcessingStatus.Parsed, 39.95m));
        store.Add("b", "billing@telekom.de", "Ihre Rechnung November", Day.AddDays(-30), ("Rechnung.pdf", ProcessingStatus.Parsed, 39.95m));
        store.Add("c", "news@shop.de", "Angebote", Day, ("message.mail.html", ProcessingStatus.NotInvoice, null));
        var handler = new SearchDocuments.Handler(store);

        var words = await handler.HandleAsync(new SearchDocuments.Query("telekom dezember"), CancellationToken.None);
        Assert.Equal(["mail:a"], words.Items.Select(g => g.Id));

        var amount = await handler.HandleAsync(new SearchDocuments.Query("39,95"), CancellationToken.None);
        Assert.Equal(2, amount.Total);

        var status = await handler.HandleAsync(new SearchDocuments.Query(Status: ProcessingStatus.NotInvoice), CancellationToken.None);
        Assert.Equal(["mail:c"], status.Items.Select(g => g.Id));

        var recent = await handler.HandleAsync(new SearchDocuments.Query(From: Day.AddDays(-7)), CancellationToken.None);
        Assert.Equal(["mail:a"], recent.Items.Select(g => g.Id));
    }

    [Fact]
    public async Task A_joined_receipt_shows_in_the_invoice_entry_and_is_counted_once()
    {
        var store = new MemoryStore();
        store.Add("paddle", "help@paddle.com", "Your Sizzy invoice", Day, ("Paddle_1.pdf", ProcessingStatus.Parsed, 65.55m), ("message.mail.html", ProcessingStatus.Covered, null));
        store.Add("paypal", "service@paypal.de", "Beleg für Ihre Zahlung an Paddle.net", Day.AddMinutes(1), "mail:paddle", ("message.mail.html", ProcessingStatus.Parsed, 65.55m));
        var handler = new SearchDocuments.Handler(store);

        var result = await handler.HandleAsync(new SearchDocuments.Query(), CancellationToken.None);

        var entry = Assert.Single(result.Items);
        Assert.Equal("mail:paddle", entry.Id);
        Assert.Equal("help@paddle.com", entry.Sender);
        Assert.Equal(["Paddle_1.pdf", "message.mail.html", "message.mail.html"], entry.Documents.Select(d => d.FileName));
        Assert.Equal("mail:paypal", entry.Documents[2].JoinedFrom);
        Assert.Equal([new SearchDocuments.Amount("EUR", 65.55m)], result.Totals);

        var byReceipt = await handler.HandleAsync(new SearchDocuments.Query("paypal"), CancellationToken.None);
        Assert.Equal(["mail:paddle"], byReceipt.Items.Select(g => g.Id));
    }

    private static SearchDocuments.Item File(string group, string fileName, DocumentKind kind, ProcessingStatus status, decimal? gross = null) =>
        new($"{group}/{fileName}", group, fileName, kind, "mail", "billing@example.com", "Your invoice", Day, status, null,
            gross is null ? null : new InvoiceData { GrossAmount = gross, InvoiceNumber = $"{kind}-{gross}", Currency = "EUR" }, null, null);

    private sealed class MemoryStore : IDocumentStore
    {
        public Task<SourceInfo?> GetSourceAsync(SourceInfo source, CancellationToken ct = default) => throw new NotSupportedException();
        public Task UpdateSourceAsync(SourceInfo source, CancellationToken ct = default) => throw new NotSupportedException();

        private readonly List<(CollectedDocument Doc, ProcessingResult? Result)> _docs = [];

        public void Add(string mailId, string sender, string subject, DateTimeOffset receivedAt, params (string File, ProcessingStatus Status, decimal? Gross)[] files) =>
            Add(mailId, sender, subject, receivedAt, null, files);

        public void Add(string mailId, string sender, string subject, DateTimeOffset receivedAt, string? joinedTo, params (string File, ProcessingStatus Status, decimal? Gross)[] files)
        {
            var source = new SourceInfo("mail", mailId, sender, subject, receivedAt, JoinedTo: joinedTo);
            foreach (var (file, status, gross) in files)
            {
                var kind = file.EndsWith(".mail.html") ? DocumentKind.MailBody : CollectedDocument.KindFromFileName(file);
                var invoice = gross is null ? null : new InvoiceData { GrossAmount = gross, Currency = "EUR", VendorName = sender };
                _docs.Add((new CollectedDocument($"{mailId}/{file}", file, file, "", kind, source),
                    new ProcessingResult(status, null, invoice, [], receivedAt)));
            }
        }

        public async IAsyncEnumerable<CollectedDocument> ListAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            foreach (var (doc, _) in _docs)
                yield return doc;
            await Task.CompletedTask;
        }

        public Task<ProcessingResult?> GetResultAsync(CollectedDocument document, CancellationToken ct = default) =>
            Task.FromResult(_docs.First(d => d.Doc == document).Result);

        public bool Exists(SourceInfo source) => throw new NotSupportedException();
        public Task<IReadOnlyList<CollectedDocument>> SaveAsync(SourceInfo source, IReadOnlyList<IncomingFile> files, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<CollectedDocument?> GetAsync(string id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SaveResultAsync(CollectedDocument document, ProcessingResult result, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
