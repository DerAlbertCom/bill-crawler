using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;

namespace BillCrawler.Infrastructure.Portals.Ksta;

/// <summary>
/// Kölner Stadt-Anzeiger (DuMont), the digital subscriptions (KStA PLUS) in "Mein Konto" on <c>www.ksta.de</c>. Billing runs on
/// Plenigo; the account page reads it through <c>/api/plenigo/customer/invoices</c> (the list) and
/// <c>/api/plenigo/customer/invoice/{id}</c> (one PDF as base64 text), which work with the login cookies.
/// </summary>
/// <remarks>
/// The login is a form with e-mail and password in an iframe that the account page opens for a visitor who is not logged
/// in; no second factor. Loading the account page also renews the short-lived Plenigo session, so the crawler always opens
/// it first. The API answers HTTP 429 to a few requests at once: the crawler asks one at a time, with a pause.
/// <para>Print subscriptions are in another portal (<c>service-ksta.dumont.de</c>) and not covered.</para>
/// </remarks>
public sealed class KstaCrawler(ILogger<KstaCrawler> logger) : IPortalCrawler
{
    private const string ApiBase = "https://www.ksta.de/api/plenigo/customer";
    private const int PageSize = 100;
    private const int MaxPages = 50;
    private const int MaxAttempts = 4;
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(1);
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    public string Name => "ksta";
    public string VendorDomain => "ksta.de";
    public Uri StartUrl { get; } = new("https://www.ksta.de/account/abo");

    // The mails from ksta.de are newsletters, which must not get an invoice because of their date.
    public bool FilesUnderVendorMails => false;

    public async IAsyncEnumerable<PortalDownload> DownloadInvoicesAsync(IPage page, PortalCredentials credentials, DateTimeOffset since,
        [EnumeratorCancellation] CancellationToken ct)
    {
        await EnsureLoggedInAsync(page, credentials, ct);

        var invoices = await ListInvoicesAsync(page, since, ct);
        logger.LogInformation("ksta: {Count} invoice(s) since {Since:d}", invoices.Count, since);
        foreach (var invoice in invoices)
        {
            var response = await GetAsync(page, $"{ApiBase}/invoice/{Uri.EscapeDataString(invoice.Id)}", ct);
            if (!response.Ok || DecodePdf(await response.TextAsync()) is not { } pdf)
            {
                logger.LogWarning("ksta: invoice {Invoice} gave HTTP {Status}, no PDF", invoice.Id, response.Status);
                continue;
            }
            yield return new PortalDownload(invoice.Id, invoice.Date, $"KStA_Rechnung_{invoice.Id}.pdf", pdf);
        }
    }

    public async Task EnsureLoggedInAsync(IPage page, PortalCredentials credentials, CancellationToken ct)
    {
        await page.GotoAsync(StartUrl.ToString(), new() { WaitUntil = WaitUntilState.DOMContentLoaded });
        var form = page.FrameLocator("iframe#mein-iframe-wrapper");
        var password = form.Locator("#password");
        // The account page: its tabs show only to a logged-in user.
        var account = page.Locator("button", new() { HasText = "Kontodetails" }).First;

        if (await FirstVisibleAsync(page, account, password, ct) == account)
            return;

        logger.LogInformation("ksta: logging in");
        await form.Locator("#email").FillAsync(credentials.Username);
        await password.FillAsync(credentials.Password);
        // Enter instead of a click, which the cookie banner over the page would catch.
        var response = await page.RunAndWaitForResponseAsync(() => password.PressAsync("Enter"),
            r => r.Request.Method == "POST" && r.Url.Contains("/oauth2/login", StringComparison.Ordinal));
        if (!response.Ok)
            throw new InvalidOperationException($"ksta: login refused (HTTP {response.Status}). Check Portals:ksta:Username and :Password.");
        try
        {
            await password.WaitForAsync(new() { State = WaitForSelectorState.Hidden, Timeout = 15_000 });
        }
        catch (TimeoutException)
        {
            throw new InvalidOperationException("ksta: login did not finish; the page may ask for something new. Try `portals run ksta --headed`.");
        }
        // Opens the account with the new session, whichever page the login led to.
        await page.GotoAsync(StartUrl.ToString(), new() { WaitUntil = WaitUntilState.DOMContentLoaded });
        if (await FirstVisibleAsync(page, account, password, ct) != account)
            throw new InvalidOperationException("ksta: the account asks for a login again, the session was not accepted.");
    }

    private static async Task<ILocator> FirstVisibleAsync(IPage page, ILocator first, ILocator second, CancellationToken ct)
    {
        for (var i = 0; i < 120; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (await first.IsVisibleAsync())
                return first;
            if (await second.IsVisibleAsync())
                return second;
            await page.WaitForTimeoutAsync(250);
        }
        throw new InvalidOperationException("ksta: neither the account nor the login form appeared (page changed?).");
    }

    // ---- API ------------------------------------------------------------------------------------------------------

    public sealed record KstaInvoice(string Id, DateTimeOffset Date);

    private async Task<IReadOnlyList<KstaInvoice>> ListInvoicesAsync(IPage page, DateTimeOffset since, CancellationToken ct)
    {
        var invoices = new List<KstaInvoice>();
        string? after = null;
        for (var i = 0; i < MaxPages; i++)
        {
            var response = await GetAsync(page, $"{ApiBase}/invoices?sort=DESC&size={PageSize}{(after is null ? "" : $"&startingAfter={Uri.EscapeDataString(after)}")}", ct);
            if (!response.Ok)
                throw new InvalidOperationException($"ksta: the invoice list answered HTTP {response.Status}.");
            var (items, next) = ParseInvoices(JsonNode.Parse(await response.TextAsync()));
            invoices.AddRange(items.Where(x => x.Date >= since));
            // Newest first: a page that ends before `since` is the last one needed.
            if (next is null || next == after || items.Count == 0 || items[^1].Date < since)
                break;
            after = next;
        }
        return invoices;
    }

    /// <summary>GET after a short pause; waits and tries again when the API says "too many requests".</summary>
    private async Task<IAPIResponse> GetAsync(IPage page, string url, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            await Task.Delay(Pause, ct);
            var response = await page.Context.APIRequest.GetAsync(url, new() { FailOnStatusCode = false });
            if (response.Status != 429 || attempt == MaxAttempts)
                return response;
            var wait = RetryDelay(response.Headers.GetValueOrDefault("retry-after"), attempt);
            logger.LogInformation("ksta: too many requests, waiting {Seconds} s", wait.TotalSeconds);
            await Task.Delay(wait, ct);
        }
    }

    /// <summary>The seconds of <c>Retry-After</c> (at most a minute), else 5, 10, 20 … seconds.</summary>
    public static TimeSpan RetryDelay(string? retryAfter, int attempt) =>
        int.TryParse(retryAfter, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            ? TimeSpan.FromSeconds(Math.Min(seconds, 60))
            : TimeSpan.FromSeconds(5 * Math.Pow(2, attempt - 1));

    /// <returns>The invoices of one page, and the id to continue after (null on the last page).</returns>
    public static (IReadOnlyList<KstaInvoice> Invoices, string? Next) ParseInvoices(JsonNode? response)
    {
        var invoices = new List<KstaInvoice>();
        foreach (var item in response?["items"]?.AsArray() ?? [])
        {
            if (IdOf(item?["invoiceId"]) is { } id
                && DateTimeOffset.TryParse(item!["invoiceDate"]?.ToString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date))
                invoices.Add(new KstaInvoice(id, NoonInBerlin(date)));
        }
        return (invoices, IdOf(response?["startingAfterId"]));
    }

    /// <summary>The PDF in an answer of base64 text; null when it holds something else.</summary>
    public static byte[]? DecodePdf(string text)
    {
        var base64 = text.Trim().Trim('"');
        var pdf = new byte[base64.Length];
        return Convert.TryFromBase64String(base64, pdf, out var length) && pdf.AsSpan(0, length).StartsWith("%PDF"u8) ? pdf[..length] : null;
    }

    private static string? IdOf(JsonNode? value) =>
        value?.GetValueKind() is JsonValueKind.Number or JsonValueKind.String && value.ToString() is { Length: > 0 } id && id != "0" ? id : null;

    /// <summary>Noon of the German day, so the day stays the same in UTC, which the store files by.</summary>
    private static DateTimeOffset NoonInBerlin(DateTimeOffset time)
    {
        var noon = TimeZoneInfo.ConvertTime(time, Berlin).Date.AddHours(12);
        return new DateTimeOffset(noon, Berlin.GetUtcOffset(noon));
    }
}
