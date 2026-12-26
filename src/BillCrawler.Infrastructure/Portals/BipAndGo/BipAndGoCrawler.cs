using System.Globalization;
using System.Runtime.CompilerServices;
using HtmlAgilityPack;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;

namespace BillCrawler.Infrastructure.Portals.BipAndGo;

/// <summary>
/// Bip&amp;Go, the French motorway toll tag. A mail announces each invoice ("Votre nouvelle facture Bip&amp;Go est disponible")
/// without a PDF; the invoices are in the customer area <c>account.bipandgo.com</c> under "Mes factures".
/// </summary>
/// <remarks>
/// The customer area is server-rendered HTML that works with the login cookies. Login is Auth0 (<c>auth.bipandgo.com</c>):
/// e-mail or customer number and password on one page, no second factor. After it, and on the account's start page,
/// Bip&amp;Go may ask to confirm the personal data (<c>check_account</c>); the crawler never answers that, since the invoice
/// page opens without it.
/// </remarks>
public sealed class BipAndGoCrawler(ILogger<BipAndGoCrawler> logger) : IPortalCrawler
{
    private const string SsoHost = "auth.bipandgo.com";
    private static readonly Uri InvoicesUrl = new("https://account.bipandgo.com/mon_compte/factures/");
    private static readonly TimeZoneInfo Paris = TimeZoneInfo.FindSystemTimeZoneById("Europe/Paris");

    public string Name => "bipandgo";
    public string VendorDomain => "bipandgo.com";
    public Uri StartUrl => InvoicesUrl;

    public async IAsyncEnumerable<PortalDownload> DownloadInvoicesAsync(IPage page, PortalCredentials credentials, DateTimeOffset since,
        [EnumeratorCancellation] CancellationToken ct)
    {
        await EnsureLoggedInAsync(page, credentials, ct);

        var response = await page.Context.APIRequest.GetAsync(InvoicesUrl.ToString(), new() { FailOnStatusCode = false });
        if (!response.Ok)
            throw new InvalidOperationException($"bipandgo: the invoice page answered HTTP {response.Status}.");
        if (new Uri(response.Url).Host == SsoHost)
            throw new InvalidOperationException("bipandgo: the customer area asks for a login again, the session was not accepted.");
        var invoices = ParseInvoices(await response.TextAsync());
        if (invoices.Count == 0)
            throw new InvalidOperationException("bipandgo: the invoice page lists no invoices (page changed, or none billed).");

        var wanted = invoices.Where(i => NoonInParis(i.Date) >= since).ToList();
        logger.LogInformation("bipandgo: {Count} of {Total} invoice(s) since {Since:d}", wanted.Count, invoices.Count, since);

        foreach (var invoice in wanted)
        {
            ct.ThrowIfCancellationRequested();
            if (invoice.OtherFiles > 0)
                logger.LogWarning("bipandgo: invoice {Number} comes with {Count} more file(s), which are not downloaded", invoice.Number, invoice.OtherFiles);

            var pdf = await page.Context.APIRequest.GetAsync(invoice.Pdf.ToString(), new() { FailOnStatusCode = false });
            var body = await pdf.BodyAsync();
            if (!pdf.Ok || !body.AsSpan().StartsWith("%PDF"u8))
            {
                logger.LogWarning("bipandgo: invoice {Number} gave HTTP {Status}, no PDF", invoice.Number, pdf.Status);
                continue;
            }
            yield return new PortalDownload(invoice.Number, NoonInParis(invoice.Date), $"BipAndGo_{invoice.Number}.pdf", body);
        }
    }

    // ---- Parsing --------------------------------------------------------------------------------------------------

    /// <param name="OtherFiles">Further downloads in the invoice's row, e.g. under "Factures comprises" (foreign tolls).</param>
    public sealed record BipAndGoInvoice(string Number, DateOnly Date, Uri Pdf, int OtherFiles = 0);

    /// <summary>The rows of "Mes factures": Facture n°, Date de facture, Date d'échéance, Montant total with the PDF link, …</summary>
    public static IReadOnlyList<BipAndGoInvoice> ParseInvoices(string html)
    {
        var document = new HtmlDocument();
        document.LoadHtml(html);
        var invoices = new List<BipAndGoInvoice>();
        foreach (var row in document.DocumentNode.Descendants("div").Where(d => d.HasClass("table__row")))
        {
            var cells = row.Elements("div").Where(c => c.HasClass("table__column"))
                .Select(c => c.Elements("div").FirstOrDefault(d => d.HasClass("table__data")))
                .Select(d => d is null ? "" : HtmlEntity.DeEntitize(d.InnerText).Trim())
                .ToList();
            var files = row.Descendants("a").Select(PdfLink).OfType<Uri>().Distinct().ToList();
            if (files.Count > 0 && cells.Count >= 2 && cells[0].Length > 0
                && DateOnly.TryParseExact(cells[1], "dd/MM/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                invoices.Add(new BipAndGoInvoice(cells[0], date, files[0], files.Count - 1));
        }
        return invoices;
    }

    /// <summary>The link's target, if it is an invoice PDF on the customer area's host.</summary>
    private static Uri? PdfLink(HtmlNode a) =>
        Uri.TryCreate(InvoicesUrl, HtmlEntity.DeEntitize(a.GetAttributeValue("href", "")), out var url)
        && url.Scheme == Uri.UriSchemeHttps && url.Host == InvoicesUrl.Host
        && url.AbsolutePath.EndsWith("_downloadPDF", StringComparison.Ordinal) ? url : null;

    /// <summary>Noon, so the day stays the same in UTC, which the store files by.</summary>
    private static DateTimeOffset NoonInParis(DateOnly date)
    {
        var noon = date.ToDateTime(new TimeOnly(12, 0));
        return new DateTimeOffset(noon, Paris.GetUtcOffset(noon));
    }

    // ---- Login ----------------------------------------------------------------------------------------------------

    public async Task EnsureLoggedInAsync(IPage page, PortalCredentials credentials, CancellationToken ct)
    {
        await page.GotoAsync(StartUrl.ToString(), new() { WaitUntil = WaitUntilState.DOMContentLoaded });
        if (new Uri(page.Url).Host != SsoHost)
            return;

        logger.LogInformation("bipandgo: logging in");
        try
        {
            await page.Locator("#username").FillAsync(credentials.Username, new() { Timeout = 15_000 });
            await page.Locator("#password").FillAsync(credentials.Password, new() { Timeout = 15_000 });
            await page.Locator("button[data-action-button-primary=true]").ClickAsync(new() { Timeout = 15_000 });
            await page.WaitForURLAsync(url => new Uri(url).Host != SsoHost,
                new() { Timeout = 30_000, WaitUntil = WaitUntilState.DOMContentLoaded });
        }
        catch (TimeoutException)
        {
            throw new InvalidOperationException($"bipandgo: login did not finish: {await ErrorTextAsync(page) ?? "still on the login page"}");
        }
    }

    private static async Task<string?> ErrorTextAsync(IPage page)
    {
        var texts = await page.Locator("#ulp-error-announcer, [id^=error-element]").AllInnerTextsAsync();
        var text = string.Join(" ", texts.Select(t => t.Trim()).Where(t => t.Length > 0).Distinct());
        return text.Length > 0 ? text : null;
    }
}
