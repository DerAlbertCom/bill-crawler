using System.Net;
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
public sealed partial class PaddleCrawler(IDocumentStore store, ILogger<PaddleCrawler> logger) : MailLinkCrawler(store, logger)
{
    public override string Name => "paddle";
    public override string VendorDomain => "paddle.com";
    public override Uri StartUrl { get; } = new("https://my.paddle.com/");

    protected override InvoiceLink? FindLink(string mailHtml) => FindInvoiceLink(mailHtml);

    protected override async Task<PortalDownload?> FetchAsync(IPage page, InvoiceLink link, SourceInfo mail, CancellationToken ct)
    {
        var response = await page.GotoAsync(link.Url.ToString(), new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        if (response is not { Ok: true } || new Uri(page.Url).Host != link.Url.Host)
        {
            Logger.LogWarning("paddle: order {Order} gave HTTP {Status} at {Url}, no invoice", link.InvoiceId, response?.Status, page.Url);
            return null;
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
        return new PortalDownload(link.InvoiceId, mail.ReceivedAt, $"Paddle_{link.InvoiceId}.pdf", pdf, mail);
    }

    /// <summary>The invoice link in a Paddle mail: <c>https://my.paddle.com/receipt/{order}/{key}</c> (or <c>/invoice/</c>).</summary>
    public static InvoiceLink? FindInvoiceLink(string mailHtml)
    {
        var match = InvoiceLinkPattern().Match(WebUtility.HtmlDecode(mailHtml));
        return match.Success ? new InvoiceLink(new Uri(match.Value), match.Groups["order"].Value) : null;
    }

    [GeneratedRegex(@"https://my\.paddle\.com/(?:receipt|invoice)/(?<order>[0-9]+(?:-[0-9]+)*)/[A-Za-z0-9-]+")]
    private static partial Regex InvoiceLinkPattern();
}
