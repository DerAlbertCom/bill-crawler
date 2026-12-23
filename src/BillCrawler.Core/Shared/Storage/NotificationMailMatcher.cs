namespace BillCrawler.Core.Shared.Storage;

/// <summary>
/// Finds the stored mail that announced an invoice fetched elsewhere (e.g. "Deine congstar Rechnung" without PDF,
/// whose PDF a portal crawler downloads). The PDF is then filed under that mail, so the invoice is one entry.
/// </summary>
public static class NotificationMailMatcher
{
    /// <summary>A mail may arrive a day before the invoice date (time zones) and up to a week after it.</summary>
    public static readonly TimeSpan Before = TimeSpan.FromDays(1), After = TimeSpan.FromDays(7);

    /// <param name="documents">Stored documents around <paramref name="invoiceDate"/>.</param>
    /// <param name="vendorDomain">The vendor's mail domain; subdomains match too (<c>info.congstar.de</c>).</param>
    /// <param name="originPrefix">Origin prefix of files this source adds (<c>portal:congstar:</c>). A mail that
    /// already holds such a file belongs to another invoice.</param>
    /// <returns>The matching mail's source, the one received closest to the invoice date; null when none fits.</returns>
    public static SourceInfo? Find(IEnumerable<CollectedDocument> documents, string vendorDomain, DateTimeOffset invoiceDate, string originPrefix)
    {
        return documents
            .Where(d => d.Source.SourceType == "mail")
            .GroupBy(d => SourceInfo.GroupIdOf(d.Source))
            .Where(g => !g.Any(d => d.Origin?.StartsWith(originPrefix, StringComparison.Ordinal) == true))
            .Select(g => g.First().Source)
            .Where(s => IsFromDomain(s.Sender, vendorDomain)
                        && s.ReceivedAt is { } r && r >= invoiceDate - Before && r <= invoiceDate + After)
            .OrderBy(s => (s.ReceivedAt!.Value - invoiceDate).Duration())
            .FirstOrDefault();
    }

    /// <summary>
    /// Mails from the vendor that hold no invoice file (PDF, image, e-invoice XML): notifications whose invoice is still
    /// on the portal. Oldest first.
    /// </summary>
    public static IReadOnlyList<SourceInfo> MailsWithoutInvoiceFile(IEnumerable<CollectedDocument> documents, string vendorDomain) =>
        documents
            .Where(d => d.Source.SourceType == "mail" && IsFromDomain(d.Source.Sender, vendorDomain))
            .GroupBy(d => SourceInfo.GroupIdOf(d.Source))
            .Where(g => !g.Any(d => d.Kind is DocumentKind.Pdf or DocumentKind.Image or DocumentKind.EInvoiceXml))
            .Select(g => g.First().Source)
            .OrderBy(s => s.ReceivedAt)
            .ToList();

    public static bool IsFromDomain(string? sender, string domain)
    {
        if (sender is null || sender.LastIndexOf('@') is var at && at < 0)
            return false;
        var host = sender[(at + 1)..].Trim().TrimEnd('>').ToLowerInvariant();
        domain = domain.ToLowerInvariant();
        return host == domain || host.EndsWith("." + domain, StringComparison.Ordinal);
    }
}
