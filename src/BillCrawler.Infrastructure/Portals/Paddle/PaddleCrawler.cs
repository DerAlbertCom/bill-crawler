using System.Net;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using BillCrawler.Core.Shared.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;

namespace BillCrawler.Infrastructure.Portals.Paddle;

/// <summary>
/// Paddle, the merchant of record for many software subscriptions (Sizzy, …). Its mails from <c>help@paddle.com</c>
/// ("Your Sizzy invoice") link to an invoice page (<c>my.paddle.com/receipt/{order}/{key}</c>, which redirects to
/// <c>/invoice/…</c>). The page opens without an account and offers no PDF, so the crawler follows the link of each
/// stored Paddle mail and prints the page to PDF, filed under that mail.
/// </summary>
/// <remarks>Printing to PDF works in headless Chromium only, so <c>portals run paddle --headed</c> fails.</remarks>
public sealed partial class PaddleCrawler(IDocumentStore store, ILogger<PaddleCrawler> logger) : IPortalCrawler
{
    private const string OriginPrefix = "portal:paddle:";

    public string Name => "paddle";
    public string VendorDomain => "paddle.com";
    public Uri StartUrl { get; } = new("https://my.paddle.com/");
    public bool NeedsLogin => false;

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

    /// <summary>Prints the linked invoice of each Paddle mail among <paramref name="documents"/> that has no PDF from here yet.</summary>
    private async IAsyncEnumerable<PortalDownload> DownloadAsync(IPage page, IReadOnlyList<CollectedDocument> documents, Func<string, bool> include,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var mails = documents
            .Where(d => d.Source.SourceType == "mail" && NotificationMailMatcher.IsFromDomain(d.Source.Sender, VendorDomain))
            .GroupBy(d => SourceInfo.GroupIdOf(d.Source))
            .Where(g => include(g.Key) && !g.Any(d => d.Origin?.StartsWith(OriginPrefix, StringComparison.Ordinal) == true))
            .OrderBy(g => g.First().Source.ReceivedAt)
            .ToList();
        logger.LogInformation("paddle: {Count} mail(s) without invoice PDF", mails.Count);

        foreach (var mail in mails)
        {
            ct.ThrowIfCancellationRequested();
            var source = mail.First().Source;
            if (mail.FirstOrDefault(d => d.Kind == DocumentKind.MailBody) is not { } body
                || FindInvoiceLink(await File.ReadAllTextAsync(body.FilePath, ct)) is not { } link)
            {
                logger.LogInformation("paddle: no invoice link in \"{Subject}\" of {Received:d}", source.Subject, source.ReceivedAt);
                continue;
            }

            var response = await page.GotoAsync(link.Url.ToString(), new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
            if (response is not { Ok: true } || new Uri(page.Url).Host != link.Url.Host)
            {
                logger.LogWarning("paddle: order {Order} gave HTTP {Status} at {Url}, no invoice", link.OrderId, response?.Status, page.Url);
                continue;
            }

            // The logo below the invoice and the hidden address dialog would print on a second page.
            await page.AddStyleTagAsync(new PageAddStyleTagOptions { Content = ".u-tac:has(> a.logo), #customer-information-modal, .ui-dialog { display: none !important; } html, body { height: auto !important; min-height: 0 !important; }" });
            byte[] pdf;
            try
            {
                pdf = await page.PdfAsync(new PagePdfOptions { Format = "A4", PrintBackground = true });
            }
            catch (PlaywrightException ex)
            {
                throw new InvalidOperationException($"paddle: printing the invoice to PDF failed (it needs a headless browser): {ex.Message}", ex);
            }
            yield return new PortalDownload(link.OrderId, source.ReceivedAt, $"Paddle_{link.OrderId}.pdf", pdf, source);
        }
    }

    public sealed record InvoiceLink(Uri Url, string OrderId);

    /// <summary>The invoice link in a Paddle mail: <c>https://my.paddle.com/receipt/{order}/{key}</c> (or <c>/invoice/</c>).</summary>
    public static InvoiceLink? FindInvoiceLink(string mailHtml)
    {
        var match = InvoiceLinkPattern().Match(WebUtility.HtmlDecode(mailHtml));
        return match.Success ? new InvoiceLink(new Uri(match.Value), match.Groups["order"].Value) : null;
    }

    [GeneratedRegex(@"https://my\.paddle\.com/(?:receipt|invoice)/(?<order>[0-9]+(?:-[0-9]+)*)/[A-Za-z0-9-]+")]
    private static partial Regex InvoiceLinkPattern();
}
