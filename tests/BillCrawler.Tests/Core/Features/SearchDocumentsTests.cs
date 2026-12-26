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

        groups.Select(g => g.Id).Should().Equal("a", "b");
        groups[0].Documents.Select(d => d.FileName).Should().Equal("Rechnung.pdf", "Rechnung.xml", "message.mail.html");
        groups[0].Status.Should().Be(ProcessingStatus.Parsed);
        (groups[0].Invoice?.InvoiceNumber).Should().Be("EInvoiceXml-20.17");
        groups[1].Status.Should().Be(ProcessingStatus.NeedsTemplate);
    }

    [Fact]
    public void Puts_a_parsed_file_before_an_unparsed_one_of_the_same_kind()
    {
        var group = SearchDocuments.GroupFiles([
            File("a", "AGB.pdf", DocumentKind.Pdf, ProcessingStatus.NeedsTemplate),
            File("a", "Invoice.pdf", DocumentKind.Pdf, ProcessingStatus.Parsed, 5),
        ]).Single();

        group.Documents[0].FileName.Should().Be("Invoice.pdf");
    }

    [Fact]
    public void A_mail_whose_attachment_a_rule_marked_is_not_an_invoice_while_its_body_is_unread()
    {
        var group = SearchDocuments.GroupFiles([
            File("n", "message.mail.html", DocumentKind.MailBody, ProcessingStatus.New),
            File("n", "Angebot.pdf", DocumentKind.Pdf, ProcessingStatus.NotInvoice) with { RuleId = "domain-spiegel-de" },
        ]).Single();

        group.Status.Should().Be(ProcessingStatus.NotInvoice);
        group.RuleId.Should().Be("domain-spiegel-de");
    }

    [Fact]
    public void A_mail_with_a_parsed_file_stays_parsed()
    {
        var group = SearchDocuments.GroupFiles([
            File("p", "message.mail.html", DocumentKind.MailBody, ProcessingStatus.NotInvoice),
            File("p", "Rechnung.xml", DocumentKind.EInvoiceXml, ProcessingStatus.Parsed, 10),
        ]).Single();

        group.Status.Should().Be(ProcessingStatus.Parsed);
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

        result.Total.Should().Be(5); // the newsletter only shows under its own status
        result.Items.Select(g => g.Id).Should().Equal("mail:m2", "mail:m1");
        result.Items[0].Documents.Count.Should().Be(2);
        result.StatusCounts.Should().Contain(new SearchDocuments.StatusCount(ProcessingStatus.NotInvoice, 1));
        result.StatusCounts.Should().Contain(new SearchDocuments.StatusCount(ProcessingStatus.Parsed, 5));
        result.Totals.Should().Equal(new SearchDocuments.Amount("EUR", 50m));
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
        words.Items.Select(g => g.Id).Should().Equal("mail:a");

        var amount = await handler.HandleAsync(new SearchDocuments.Query("39,95"), CancellationToken.None);
        amount.Total.Should().Be(2);

        var status = await handler.HandleAsync(new SearchDocuments.Query(Status: ProcessingStatus.NotInvoice), CancellationToken.None);
        status.Items.Select(g => g.Id).Should().Equal("mail:c");

        var recent = await handler.HandleAsync(new SearchDocuments.Query(From: Day.AddDays(-7)), CancellationToken.None);
        recent.Items.Select(g => g.Id).Should().Equal("mail:a");
    }

    [Theory]
    [InlineData("GBP", "mail:gb")]
    [InlineData("gbp 10,79", "mail:gb")]
    [InlineData("£", "mail:gb")]
    [InlineData("£10.79", "mail:gb")]
    [InlineData("$", "mail:us")]
    [InlineData("CHF", "mail:ch")]
    [InlineData("EUR", "mail:de")]
    public async Task Finds_invoices_by_currency(string text, string expected)
    {
        var store = new MemoryStore();
        store.Add("gb", "a@tesla.com", "Charging", Day, ("1.pdf", ProcessingStatus.Parsed, 10.79m));
        store.Add("us", "a@ghost.org", "Plan", Day, ("2.pdf", ProcessingStatus.Parsed, 5m));
        store.Add("ch", "a@shop.ch", "Order", Day, ("3.pdf", ProcessingStatus.Parsed, 7m));
        store.Add("de", "a@telekom.de", "Phone", Day, ("4.pdf", ProcessingStatus.Parsed, 10.79m));
        store.SetCurrency("gb", "GBP");
        store.SetCurrency("us", "USD");
        store.SetCurrency("ch", "CHF");
        store.SetCurrency("de", null); // counts as EUR, as in the totals

        var result = await new SearchDocuments.Handler(store).HandleAsync(new SearchDocuments.Query(text), CancellationToken.None);

        result.Items.Select(g => g.Id).Should().Equal(expected);
    }

    [Fact]
    public async Task A_joined_receipt_shows_in_the_invoice_entry_and_is_counted_once()
    {
        var store = new MemoryStore();
        store.Add("paddle", "help@paddle.com", "Your Sizzy invoice", Day, ("Paddle_1.pdf", ProcessingStatus.Parsed, 65.55m), ("message.mail.html", ProcessingStatus.Covered, null));
        store.Add("paypal", "service@paypal.de", "Beleg für Ihre Zahlung an Paddle.net", Day.AddMinutes(1), "mail:paddle", ("message.mail.html", ProcessingStatus.Parsed, 65.55m));
        var handler = new SearchDocuments.Handler(store);

        var result = await handler.HandleAsync(new SearchDocuments.Query(), CancellationToken.None);

        var entry = result.Items.Should().ContainSingle().Subject;
        entry.Id.Should().Be("mail:paddle");
        entry.Sender.Should().Be("help@paddle.com");
        entry.Documents.Select(d => d.FileName).Should().Equal("Paddle_1.pdf", "message.mail.html", "message.mail.html");
        entry.Documents[2].JoinedFrom.Should().Be("mail:paypal");
        result.Totals.Should().Equal(new SearchDocuments.Amount("EUR", 65.55m));

        var byReceipt = await handler.HandleAsync(new SearchDocuments.Query("paypal"), CancellationToken.None);
        byReceipt.Items.Select(g => g.Id).Should().Equal("mail:paddle");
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

        public void SetCurrency(string mailId, string? currency)
        {
            for (var i = 0; i < _docs.Count; i++)
            {
                if (_docs[i] is { Result: { Invoice: { } invoice } result } entry && entry.Doc.Source.SourceId == mailId)
                    _docs[i] = (entry.Doc, result with { Invoice = invoice with { Currency = currency } });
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
