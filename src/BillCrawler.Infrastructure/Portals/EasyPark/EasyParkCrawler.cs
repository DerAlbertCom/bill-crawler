using System.Net;
using System.Text.RegularExpressions;
using BillCrawler.Core.Shared.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;

namespace BillCrawler.Infrastructure.Portals.EasyPark;

/// <summary>
/// EasyPark (parking app). Its mails from <c>no-reply@easypark.net</c> ("Your EasyPark receipt") carry no attachment,
/// only a "Beleg herunterladen" link straight to the PDF
/// (<c>epic-api.easyparksystem.net/rest/resources/billinginfos/{billing}/{key}/receipt.pdf</c>), which opens without an
/// account. The crawler downloads that PDF for each stored EasyPark mail and files it under that mail.
/// </summary>
/// <remarks>EasyPark sometimes sends the same mail twice; the second copy links the same receipt and gets no file.</remarks>
public sealed partial class EasyParkCrawler(IDocumentStore store, ILogger<EasyParkCrawler> logger) : MailLinkCrawler(store, logger)
{
    public override string Name => "easypark";
    public override string VendorDomain => "easypark.net";
    public override Uri StartUrl { get; } = new("https://www.easypark.de/");

    protected override InvoiceLink? FindLink(string mailHtml) => FindReceiptLink(mailHtml);

    protected override async Task<PortalDownload?> FetchAsync(IPage page, InvoiceLink link, SourceInfo mail, CancellationToken ct)
    {
        var response = await page.Context.APIRequest.GetAsync(link.Url.ToString());
        var contentType = response.Headers.TryGetValue("content-type", out var type) ? type : "";
        if (!response.Ok || !contentType.StartsWith("application/pdf", StringComparison.OrdinalIgnoreCase))
        {
            Logger.LogWarning("easypark: receipt {Receipt} gave HTTP {Status} ({ContentType}), no invoice", link.InvoiceId, response.Status, contentType);
            return null;
        }
        return new PortalDownload(link.InvoiceId, mail.ReceivedAt, $"EasyPark_{link.InvoiceId}.pdf", await response.BodyAsync(), mail);
    }

    /// <summary>The receipt link in an EasyPark mail; its billing number is the receipt's "Belegverweis".</summary>
    public static InvoiceLink? FindReceiptLink(string mailHtml)
    {
        var match = ReceiptLinkPattern().Match(WebUtility.HtmlDecode(mailHtml));
        return match.Success ? new InvoiceLink(new Uri(match.Value), match.Groups["billing"].Value) : null;
    }

    [GeneratedRegex(@"https://epic-api\.easyparksystem\.net/rest/resources/billinginfos/(?<billing>[0-9]+)/[A-Za-z0-9-]+/receipt\.pdf")]
    private static partial Regex ReceiptLinkPattern();
}
