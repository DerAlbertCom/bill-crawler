using System.Globalization;
using BillCrawler.Core.Shared.Storage;

namespace BillCrawler.Core.Features.Documents.SearchDocuments;

/// <summary>
/// Slice: search and filter the stored documents, one row per mail (or other source item), newest first,
/// a page at a time. Status counts and totals cover every match, not just the page.
/// </summary>
public static class SearchDocuments
{
    public const int MaxPageSize = 200;

    /// <param name="Text">Words that must all appear in sender, subject, mail folder, file names, vendor, invoice or customer number, amount or currency (<c>GBP</c>, <c>£</c>).</param>
    /// <param name="Status">Only mails in this state. Null: all except <see cref="ProcessingStatus.NotInvoice"/>.</param>
    /// <param name="From">Received on or after.</param>
    /// <param name="Before">Received before.</param>
    /// <param name="Source">Source type: <c>mail</c>, <c>import</c> or <c>portal</c>.</param>
    /// <param name="Page">1-based.</param>
    public sealed record Query(
        string? Text = null,
        ProcessingStatus? Status = null,
        DateTimeOffset? From = null,
        DateTimeOffset? Before = null,
        string? Source = null,
        int Page = 1,
        int PageSize = 50);

    /// <param name="GroupId">The entry the file shows under: its own item, or the item it was joined to.</param>
    /// <param name="JoinedFrom">The file's own item when it was joined into another (a PayPal receipt in the vendor's invoice).</param>
    public sealed record Item(
        string Id,
        string GroupId,
        string FileName,
        DocumentKind Kind,
        string SourceType,
        string? Sender,
        string? Subject,
        DateTimeOffset? ReceivedAt,
        ProcessingStatus Status,
        string? TemplateId,
        InvoiceData? Invoice,
        string? RuleId,
        UserMark? Mark,
        string? Folder = null,
        string? JoinedFrom = null);

    /// <summary>All files of one source item, counted as one invoice.</summary>
    /// <param name="Documents">Viewing order: the invoice first, the mail body last, then files joined in from other items.</param>
    /// <param name="Status">The best status of its files: one parsed file makes the whole mail parsed.</param>
    /// <param name="Invoice">From the most reliable parsed file: e-invoice XML beats text extraction.</param>
    public sealed record Group(
        string Id,
        IReadOnlyList<Item> Documents,
        ProcessingStatus Status,
        string? Sender,
        string? Subject,
        string SourceType,
        DateTimeOffset? ReceivedAt,
        InvoiceData? Invoice,
        string? RuleId,
        UserMark? Mark,
        string? Folder = null);

    public sealed record StatusCount(ProcessingStatus Status, int Count);

    public sealed record Amount(string Currency, decimal Gross);

    /// <param name="Total">Number of matching mails over all pages.</param>
    /// <param name="StatusCounts">Matches per status, ignoring the status filter (for the filter chips).</param>
    /// <param name="Totals">Gross sum of the matching invoices per currency.</param>
    public sealed record Result(
        IReadOnlyList<Group> Items,
        int Total,
        int Page,
        int PageSize,
        IReadOnlyList<StatusCount> StatusCounts,
        IReadOnlyList<Amount> Totals);

    public sealed class Handler(IDocumentStore store) : IHandler
    {
        public async Task<Result> HandleAsync(Query query, CancellationToken ct)
        {
            var pageSize = Math.Clamp(query.PageSize, 1, MaxPageSize);
            var page = Math.Max(1, query.Page);
            var words = (query.Text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

            var items = new List<Item>();
            await foreach (var doc in store.ListAsync(query.From, query.Before, ct))
            {
                if (query.Source is { Length: > 0 } source && !string.Equals(doc.Source.SourceType, source, StringComparison.OrdinalIgnoreCase))
                    continue;
                var result = await store.GetResultAsync(doc, ct);
                items.Add(new Item(doc.Id, SourceInfo.EntryIdOf(doc.Source), doc.FileName, doc.Kind, doc.Source.SourceType, doc.Source.Sender,
                    doc.Source.Subject, doc.Source.ReceivedAt, result?.Status ?? ProcessingStatus.New, result?.TemplateId, result?.Invoice,
                    result?.RuleId, result?.Mark, doc.Source.Folder,
                    doc.Source.JoinedTo is null ? null : SourceInfo.GroupIdOf(doc.Source)));
            }

            var matches = GroupFiles(items).Where(g => Matches(g, words)).ToList();
            var counts = matches.GroupBy(g => g.Status).Select(s => new StatusCount(s.Key, s.Count())).OrderBy(c => c.Status).ToList();
            var filtered = matches
                .Where(g => query.Status is { } wanted ? g.Status == wanted : g.Status != ProcessingStatus.NotInvoice)
                .OrderByDescending(g => g.ReceivedAt)
                .ThenBy(g => g.Id, StringComparer.Ordinal)
                .ToList();
            var totals = filtered
                .Where(g => g.Invoice?.GrossAmount is not null)
                .GroupBy(g => g.Invoice!.Currency ?? "EUR")
                .Select(c => new Amount(c.Key, c.Sum(g => g.Invoice!.GrossAmount!.Value)))
                .OrderBy(a => a.Currency)
                .ToList();

            return new Result(filtered.Skip((page - 1) * pageSize).Take(pageSize).ToList(), filtered.Count, page, pageSize, counts, totals);
        }
    }

    /// <summary>Rank for the group status: one parsed file makes the mail parsed; a rule-marked attachment beats an unread body.</summary>
    private static int StatusRank(ProcessingStatus s) => s switch
    {
        ProcessingStatus.Parsed => 0,
        ProcessingStatus.Covered => 1,
        ProcessingStatus.NotInvoice => 2,
        ProcessingStatus.NeedsTemplate => 3,
        ProcessingStatus.ParseFailed => 4,
        ProcessingStatus.NeedsOcr => 5,
        _ => 6,
    };

    /// <summary>What a person wants to see first: the invoice document, not the XML or the mail around it.</summary>
    private static int ViewRank(DocumentKind k) => k switch
    {
        DocumentKind.Pdf => 0,
        DocumentKind.Image => 1,
        DocumentKind.Html => 2,
        DocumentKind.EInvoiceXml => 3,
        DocumentKind.MailBody => 4,
        _ => 5,
    };

    /// <summary>Which parsed file to trust for the figures: structured e-invoice data beats text extraction.</summary>
    private static int DataRank(DocumentKind k) => k switch
    {
        DocumentKind.EInvoiceXml => 0,
        DocumentKind.Pdf => 1,
        DocumentKind.Image => 2,
        DocumentKind.Html => 3,
        DocumentKind.MailBody => 4,
        _ => 5,
    };

    public static IEnumerable<Group> GroupFiles(IEnumerable<Item> items) =>
        items.GroupBy(i => i.GroupId).Select(g =>
        {
            var documents = g
                .OrderBy(d => d.JoinedFrom is not null)
                .ThenBy(d => d.Status != ProcessingStatus.Parsed)
                .ThenBy(d => ViewRank(d.Kind))
                .ThenBy(d => d.FileName, StringComparer.OrdinalIgnoreCase)
                .ToList();
            // Sender, subject and date are the entry's own, not those of a receipt joined into it.
            var first = documents.FirstOrDefault(d => d.JoinedFrom is null) ?? documents[0];
            return new Group(
                g.Key,
                documents,
                g.Select(d => d.Status).MinBy(StatusRank),
                first.Sender,
                first.Subject,
                first.SourceType,
                first.ReceivedAt,
                g.Where(d => d.Invoice is not null).OrderBy(d => d.JoinedFrom is not null).ThenBy(d => DataRank(d.Kind)).FirstOrDefault()?.Invoice,
                g.FirstOrDefault(d => d.RuleId is not null)?.RuleId,
                g.FirstOrDefault(d => d.Mark is not null)?.Mark,
                first.Folder);
        });

    /// <summary>The currency as code and as the list shows it, e.g. <c>GBP £10.79</c>.</summary>
    private static string CurrencyWords(string code, decimal gross)
    {
        var symbol = code.ToUpperInvariant() switch { "EUR" => "€", "USD" => "$", "GBP" => "£", _ => null };
        return symbol is null ? code : string.Create(CultureInfo.InvariantCulture, $"{code} {symbol}{gross:0.00}");
    }

    private static bool Matches(Group g, string[] words)
    {
        if (words.Length == 0)
            return true;
        var invoice = g.Invoice;
        var haystack = string.Join('\n', new[]
        {
            g.Sender, g.Subject, g.Folder, invoice?.VendorName, invoice?.InvoiceNumber, invoice?.CustomerNumber,
            invoice?.GrossAmount?.ToString("0.00", CultureInfo.InvariantCulture),
            invoice?.GrossAmount?.ToString("0.00", CultureInfo.GetCultureInfo("de-DE")),
            invoice?.GrossAmount is { } gross ? CurrencyWords(invoice.Currency ?? "EUR", gross) : null,
        }.Concat(g.Documents.Select(d => d.FileName))
            .Concat(g.Documents.Where(d => d.JoinedFrom is not null).SelectMany(d => new[] { d.Sender, d.Subject }))
            .Where(s => !string.IsNullOrEmpty(s)));
        return words.All(w => haystack.Contains(w, StringComparison.OrdinalIgnoreCase));
    }
}
