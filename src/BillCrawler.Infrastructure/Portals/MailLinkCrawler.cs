using System.Runtime.CompilerServices;
using BillCrawler.Core.Shared.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;

namespace BillCrawler.Infrastructure.Portals;

/// <summary>A link in a vendor's mail that leads to one invoice, and the id the invoice is stored under.</summary>
public sealed record InvoiceLink(Uri Url, string InvoiceId);

/// <summary>
/// A portal without login: the vendor's mail links to a public invoice (a page or a PDF). For each stored mail from
/// <see cref="VendorDomain"/> that has no file from this portal yet, the crawler reads the link from the mail body and
/// fetches the invoice, filed under exactly that mail. A rerun adds nothing.
/// </summary>
public abstract class MailLinkCrawler(IDocumentStore store, ILogger logger) : IPortalCrawler
{
    public abstract string Name { get; }
    public abstract string VendorDomain { get; }
    public abstract Uri StartUrl { get; }
    public bool NeedsLogin => false;

    protected ILogger Logger { get; } = logger;

    /// <summary>The invoice link in a mail body of this vendor; null when the mail has none.</summary>
    protected abstract InvoiceLink? FindLink(string mailHtml);

    public string? LinkedInvoiceId(string mailHtml) => FindLink(mailHtml)?.InvoiceId;

    /// <summary>Fetches the invoice behind <paramref name="link"/> as a PDF; null (after logging why) when there is none.</summary>
    protected abstract Task<PortalDownload?> FetchAsync(IPage page, InvoiceLink link, SourceInfo mail, CancellationToken ct);

    public Task EnsureLoggedInAsync(IPage page, PortalCredentials credentials, CancellationToken ct) => Task.CompletedTask;

    public async IAsyncEnumerable<PortalDownload> DownloadInvoicesAsync(IPage page, PortalCredentials credentials, DateTimeOffset since,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var documents = await store.ListAsync(since, null, ct).ToListAsync(ct);
        await foreach (var download in DownloadAsync(page, documents, _ => true, ct))
            yield return download;
    }

    public async IAsyncEnumerable<PortalDownload> DownloadForMailsAsync(IPage page, IReadOnlyList<SourceInfo> mails,
        [EnumeratorCancellation] CancellationToken ct)
    {
        if (mails.Count == 0)
            yield break;
        var wanted = mails.Select(SourceInfo.GroupIdOf).ToHashSet();
        var from = mails.Min(m => m.ReceivedAt) ?? DateTimeOffset.MinValue;
        var to = mails.Max(m => m.ReceivedAt) ?? DateTimeOffset.MaxValue;
        var documents = await store.ListAsync(from.AddDays(-1), to.AddDays(1), ct).ToListAsync(ct);
        await foreach (var download in DownloadAsync(page, documents, wanted.Contains, ct))
            yield return download;
    }

    /// <summary>Fetches the linked invoice of each vendor mail among <paramref name="documents"/> that has no file from here yet.</summary>
    private async IAsyncEnumerable<PortalDownload> DownloadAsync(IPage page, IReadOnlyList<CollectedDocument> documents, Func<string, bool> include,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var originPrefix = $"portal:{Name}:";
        var mails = documents
            .Where(d => d.Source.SourceType == "mail" && NotificationMailMatcher.IsFromDomain(d.Source.Sender, VendorDomain))
            .GroupBy(d => SourceInfo.GroupIdOf(d.Source))
            .Where(g => include(g.Key) && !g.Any(d => d.Origin?.StartsWith(originPrefix, StringComparison.Ordinal) == true))
            .OrderBy(g => g.First().Source.ReceivedAt)
            .ToList();
        Logger.LogInformation("{Portal}: {Count} mail(s) without invoice file", Name, mails.Count);

        foreach (var mail in mails)
        {
            ct.ThrowIfCancellationRequested();
            var source = mail.First().Source;
            if (mail.FirstOrDefault(d => d.Kind == DocumentKind.MailBody) is not { } body
                || FindLink(await File.ReadAllTextAsync(body.FilePath, ct)) is not { } link)
            {
                Logger.LogInformation("{Portal}: no invoice link in \"{Subject}\" of {Received:d}", Name, source.Subject, source.ReceivedAt);
                continue;
            }
            if (await FetchAsync(page, link, source, ct) is { } download)
                yield return download;
        }
    }
}
