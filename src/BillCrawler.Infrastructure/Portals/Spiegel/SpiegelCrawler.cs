using System.Globalization;
using System.Runtime.CompilerServices;
using HtmlAgilityPack;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;

namespace BillCrawler.Infrastructure.Portals.Spiegel;

/// <summary>
/// SPIEGEL-Verlag subscriptions (SPIEGEL+ and others) from the customer account <c>gruppenkonto.spiegel.de</c>. SPIEGEL sends
/// no invoice mails; payments by PayPal only leave PayPal's receipt, which is joined to the invoice by
/// <see cref="Core.Shared.Storage.PaymentReceiptMatcher"/>.
/// </summary>
/// <remarks>
/// The account is server-rendered HTML that works with the login cookies: "Abonnements" lists the subscriptions, past ones
/// included, each with a link to its invoices (<c>rechnungen2.html?dnt_uSubId=</c>), a table with one PDF link per
/// invoice (<c>&amp;dnt_downloadInvoiceId=</c>).
/// <para>Login is SPIEGEL's Keycloak (<c>login.spiegel.de</c>): e-mail, then password, no second factor. With "Angemeldet
/// bleiben" the session lasts for months.</para>
/// </remarks>
public sealed class SpiegelCrawler(ILogger<SpiegelCrawler> logger) : IPortalCrawler
{
    private const string SsoHost = "login.spiegel.de";
    private static readonly Uri SubscriptionsUrl = new("https://gruppenkonto.spiegel.de/meinkonto/abonnements/anzeigen.html");
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    public string Name => "spiegel";
    public string VendorDomain => "spiegel.de";
    public Uri StartUrl => SubscriptionsUrl;

    // The mails from spiegel.de are newsletters and offers, which must not get an invoice because of their date.
    public bool FilesUnderVendorMails => false;

    public async IAsyncEnumerable<PortalDownload> DownloadInvoicesAsync(IPage page, PortalCredentials credentials, DateTimeOffset since,
        [EnumeratorCancellation] CancellationToken ct)
    {
        await EnsureLoggedInAsync(page, credentials, ct);

        var subscriptions = ParseSubscriptionLinks(await GetHtmlAsync(page, SubscriptionsUrl));
        if (subscriptions.Count == 0)
            throw new InvalidOperationException("spiegel: the account lists no subscription with invoices (page changed, or none booked).");

        foreach (var subscription in subscriptions)
        {
            ct.ThrowIfCancellationRequested();
            var invoices = ParseInvoices(await GetHtmlAsync(page, subscription), subscription);
            var wanted = invoices.Where(i => AtBerlin(i.Date) >= since).ToList();
            logger.LogInformation("spiegel: {Count} of {Total} invoice(s) since {Since:d} in {Subscription}",
                wanted.Count, invoices.Count, since, subscription.Query);

            foreach (var invoice in wanted)
            {
                ct.ThrowIfCancellationRequested();
                var response = await page.Context.APIRequest.GetAsync(invoice.Pdf.ToString(), new() { FailOnStatusCode = false });
                var body = await response.BodyAsync();
                if (!response.Ok || !body.AsSpan().StartsWith("%PDF"u8))
                {
                    logger.LogWarning("spiegel: invoice {Number} gave HTTP {Status}, no PDF", invoice.Number, response.Status);
                    continue;
                }
                yield return new PortalDownload(invoice.Number, AtBerlin(invoice.Date), $"SPIEGEL_Rechnung_{invoice.Number}.pdf", body);
            }
        }
    }

    private static async Task<string> GetHtmlAsync(IPage page, Uri url)
    {
        var response = await page.Context.APIRequest.GetAsync(url.ToString(), new() { FailOnStatusCode = false });
        if (!response.Ok)
            throw new InvalidOperationException($"spiegel: {url.AbsolutePath} answered HTTP {response.Status}.");
        if (new Uri(response.Url).Host == SsoHost)
            throw new InvalidOperationException("spiegel: the account asks for a login again, the session was not accepted.");
        return await response.TextAsync();
    }

    // ---- Parsing --------------------------------------------------------------------------------------------------

    public sealed record SpiegelInvoice(string Number, DateOnly Date, Uri Pdf);

    /// <summary>The "Rechnungen" link of each subscription on the page "Abonnements".</summary>
    public static IReadOnlyList<Uri> ParseSubscriptionLinks(string html) =>
        Load(html).Descendants("a")
            .Select(a => AccountLink(a, SubscriptionsUrl))
            .OfType<Uri>()
            .Where(u => u.AbsolutePath.Contains("/abonnements/rechnungen", StringComparison.Ordinal))
            .Distinct()
            .ToList();

    /// <summary>The rows of the invoice table: Datum, Rechnungsnummer, Beschreibung, Preis, PDF-Download.</summary>
    public static IReadOnlyList<SpiegelInvoice> ParseInvoices(string html, Uri pageUrl)
    {
        var invoices = new List<SpiegelInvoice>();
        foreach (var row in Load(html).Descendants("tr"))
        {
            var cells = row.Elements("td").Select(c => HtmlEntity.DeEntitize(c.InnerText).Trim()).ToList();
            var pdf = row.Descendants("a").Select(a => AccountLink(a, pageUrl))
                .FirstOrDefault(u => u?.Query.Contains("dnt_downloadInvoiceId=", StringComparison.Ordinal) == true);
            if (pdf is not null && cells.Count >= 2 && cells[1].Length > 0
                && DateOnly.TryParseExact(cells[0], "dd.MM.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                invoices.Add(new SpiegelInvoice(cells[1], date, pdf));
        }
        return invoices;
    }

    private static HtmlNode Load(string html)
    {
        var document = new HtmlDocument();
        document.LoadHtml(html);
        return document.DocumentNode;
    }

    /// <summary>The link's target, if it stays on the account's host.</summary>
    private static Uri? AccountLink(HtmlNode a, Uri pageUrl) =>
        Uri.TryCreate(pageUrl, HtmlEntity.DeEntitize(a.GetAttributeValue("href", "")), out var url)
        && url.Scheme == Uri.UriSchemeHttps && url.Host == SubscriptionsUrl.Host ? url : null;

    /// <summary>Noon, so the day stays the same in UTC, which the store files by.</summary>
    private static DateTimeOffset AtBerlin(DateOnly date)
    {
        var noon = date.ToDateTime(new TimeOnly(12, 0));
        return new DateTimeOffset(noon, Berlin.GetUtcOffset(noon));
    }

    // ---- Login ----------------------------------------------------------------------------------------------------

    public async Task EnsureLoggedInAsync(IPage page, PortalCredentials credentials, CancellationToken ct)
    {
        await page.GotoAsync(StartUrl.ToString(), new() { WaitUntil = WaitUntilState.DOMContentLoaded });
        if (new Uri(page.Url).Host != SsoHost)
            return;

        logger.LogInformation("spiegel: logging in");
        // The SSO may remember the user and start at the password page.
        var username = page.Locator("#username");
        var password = page.Locator("#password");
        await username.Or(password).First.WaitForAsync(new() { Timeout = 15_000 });
        if (await username.IsVisibleAsync())
        {
            await username.FillAsync(credentials.Username);
            if (await page.Locator("#rememberMe").IsVisibleAsync())
                await page.Locator("#rememberMe").CheckAsync();
            await page.ClickAsync("#kc-login");
        }
        try
        {
            await password.WaitForAsync(new() { Timeout = 15_000 });
            await password.FillAsync(credentials.Password);
            await page.ClickAsync("#kc-login");
            await page.WaitForURLAsync(url => new Uri(url).Host != SsoHost,
                new() { Timeout = 30_000, WaitUntil = WaitUntilState.DOMContentLoaded });
        }
        catch (TimeoutException)
        {
            throw new InvalidOperationException($"spiegel: login did not finish: {await ErrorTextAsync(page) ?? "still on the login page"}");
        }
    }

    private static async Task<string?> ErrorTextAsync(IPage page)
    {
        var texts = await page.Locator("[role=alert], .kc-feedback-text, [id^=input-error], #kc-page-title").AllInnerTextsAsync();
        var text = string.Join(" ", texts.Select(t => t.Trim()).Where(t => t.Length > 0));
        return text.Length > 0 ? text : null;
    }
}
