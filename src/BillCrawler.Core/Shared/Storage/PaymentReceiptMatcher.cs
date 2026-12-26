using System.Text.RegularExpressions;

namespace BillCrawler.Core.Shared.Storage;

/// <summary>
/// Pairs a payment provider's receipt (PayPal: "Beleg für Ihre Zahlung an Paddle.net") with the invoice the merchant
/// sent for the same payment, so the payment is one entry and counted once. The receipt is joined into the invoice.
/// </summary>
/// <remarks>
/// A pair needs the same gross amount and currency, invoice dates at most <see cref="MaxDaysApart"/> days apart, and a
/// word of the receipt's merchant name (<c>Paddle.net</c> → <c>paddle</c>) in the invoice's sender domain or vendor name.
/// Brands paid under another name (YouTube as Google) are in <see cref="PaidAs"/>.
/// </remarks>
public static partial class PaymentReceiptMatcher
{
    public const int MaxDaysApart = 3;

    /// <summary>Senders of payment receipts; subdomains match too.</summary>
    public static readonly IReadOnlyList<string> ReceiptDomains = ["paypal.de", "paypal.com"];

    /// <summary>Parts of merchant names that say nothing about who the merchant is.</summary>
    private static readonly HashSet<string> NoiseWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "com", "net", "org", "www", "de", "co", "uk", "io", "app", "gmbh", "ltd", "inc", "llc", "ag", "kg", "ug", "mbh",
        "limited", "market", "store", "shop", "the", "und", "and", "europe", "eu", "online", "services", "payments",
    };

    /// <summary>Brands whose payments go to another merchant name: PayPal shows a YouTube payment as "Google".</summary>
    private static readonly Dictionary<string, string> PaidAs = new(StringComparer.OrdinalIgnoreCase)
    {
        ["youtube"] = "google",
    };

    /// <summary>One stored item with the invoice parsed from it.</summary>
    public sealed record Entry(SourceInfo Source, InvoiceData Invoice);

    public static bool IsReceipt(SourceInfo source) =>
        ReceiptDomains.Any(d => NotificationMailMatcher.IsFromDomain(source.Sender, d));

    /// <returns>Receipts not joined yet, each with the source of the invoice it belongs to. Each invoice takes one receipt.</returns>
    public static IReadOnlyList<(SourceInfo Receipt, SourceInfo Invoice)> Match(IReadOnlyCollection<Entry> entries)
    {
        var taken = entries.Where(e => e.Source.JoinedTo is not null).Select(e => e.Source.JoinedTo!).ToHashSet();
        var invoices = entries.Where(e => !IsReceipt(e.Source) && e.Source.JoinedTo is null).ToList();
        var pairs = new List<(SourceInfo, SourceInfo)>();

        foreach (var receipt in entries.Where(e => IsReceipt(e.Source) && e.Source.JoinedTo is null).OrderBy(e => e.Source.ReceivedAt))
        {
            var words = MerchantWords(receipt.Invoice.VendorName);
            if (words.Count == 0 || receipt.Invoice.GrossAmount is not { } gross || DateOf(receipt) is not { } date)
                continue;

            var match = invoices
                .Where(i => !taken.Contains(SourceInfo.GroupIdOf(i.Source))
                            && i.Invoice.GrossAmount == gross
                            && string.Equals(i.Invoice.Currency ?? "EUR", receipt.Invoice.Currency ?? "EUR", StringComparison.OrdinalIgnoreCase)
                            && DateOf(i) is { } d && Math.Abs(d.DayNumber - date.DayNumber) <= MaxDaysApart
                            && NamesMerchant(i, words))
                .OrderBy(i => Math.Abs(DateOf(i)!.Value.DayNumber - date.DayNumber))
                .FirstOrDefault();
            if (match is null)
                continue;

            taken.Add(SourceInfo.GroupIdOf(match.Source));
            pairs.Add((receipt.Source, match.Source));
        }
        return pairs;
    }

    /// <summary>The distinctive words of a merchant name: <c>Paddle.net</c> → <c>paddle</c>.</summary>
    public static IReadOnlyList<string> MerchantWords(string? vendorName) =>
        Words().Matches(vendorName ?? "")
        .Select(m => m.Value)
        .Where(w => w.Length >= 3 && !NoiseWords.Contains(w))
        .Select(w => w.ToLowerInvariant())
        .Distinct()
        .ToList();

    private static bool NamesMerchant(Entry invoice, IReadOnlyList<string> words)
    {
        var sender = invoice.Source.Sender ?? "";
        var domain = sender.LastIndexOf('@') is var at and >= 0 ? sender[(at + 1)..] : "";
        var names = MerchantWords(domain).Concat(MerchantWords(invoice.Invoice.VendorName)).ToHashSet();
        names.UnionWith(names.Where(PaidAs.ContainsKey).Select(n => PaidAs[n]).ToList());
        return words.Any(names.Contains);
    }

    private static DateOnly? DateOf(Entry e) =>
        e.Invoice.InvoiceDate ?? (e.Source.ReceivedAt is { } r ? DateOnly.FromDateTime(r.UtcDateTime) : null);

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Words();
}
