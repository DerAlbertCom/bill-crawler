using System.Globalization;
using System.Runtime.CompilerServices;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;

namespace BillCrawler.Infrastructure.Portals.Leo;

/// <summary>
/// LEO Pur (the ad-free subscription of <c>dict.leo.org</c>). LEO announces each renewal by mail ("LEO Pur renewal (order
/// number: …)") with only its terms attached; the invoice is in the account under "Rechnungen".
/// </summary>
/// <remarks>
/// The account page reads an XML API under <c>/api/v2/myleo/</c>. <c>refreshToken.php</c> turns the login cookie into a
/// bearer token, <c>edit.php</c> gives the account with its payments (<c>transaction</c>), <c>printBill.pdf</c> the invoice
/// of one. The login is a form with e-mail and password, no second factor; its cookie lasts a year.
/// </remarks>
public sealed class LeoCrawler(ILogger<LeoCrawler> logger) : IPortalCrawler
{
    private const string Api = "https://dict.leo.org/api/v2/myleo";
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    public string Name => "leo";
    public string VendorDomain => "leo.org";
    public Uri StartUrl { get; } = new("https://dict.leo.org/myleo/bills?lp=ende&lang=de");

    public async IAsyncEnumerable<PortalDownload> DownloadInvoicesAsync(IPage page, PortalCredentials credentials, DateTimeOffset since,
        [EnumeratorCancellation] CancellationToken ct)
    {
        await EnsureLoggedInAsync(page, credentials, ct);
        var token = await GetTokenAsync(page) ?? throw new InvalidOperationException("leo: the session was not accepted.");

        var account = await FetchAsync(page, $"{Api}/edit.php", token, "ajax=info&postback=edit&lp=ende&lang=de&object=select&action=init");
        if (account.Status != 200)
            throw new InvalidOperationException($"leo: the account answered HTTP {account.Status}.");
        var bills = ParseBills(account.Text)
            ?? throw new InvalidOperationException("leo: the account answer has no list of payments (API changed).");
        var wanted = bills.Where(b => b.Date >= since).ToList();
        logger.LogInformation("leo: {Count} of {Total} invoice(s) since {Since:d}", wanted.Count, bills.Count, since);

        foreach (var bill in wanted)
        {
            ct.ThrowIfCancellationRequested();
            var pdf = await FetchAsync(page, $"{Api}/printBill.pdf?idtransaction={Uri.EscapeDataString(bill.Id)}", token, null);
            var content = pdf.Content;
            if (!content.AsSpan().StartsWith("%PDF"u8))
            {
                logger.LogWarning("leo: invoice {Invoice} gave HTTP {Status}, no PDF", bill.Id, pdf.Status);
                continue;
            }
            yield return new PortalDownload(bill.Id, bill.Date, $"LEO_Rechnung_{bill.Id}.pdf", content);
        }
    }

    public async Task EnsureLoggedInAsync(IPage page, PortalCredentials credentials, CancellationToken ct)
    {
        await page.GotoAsync(StartUrl.ToString(), new() { WaitUntil = WaitUntilState.DOMContentLoaded });
        if (await GetTokenAsync(page) is not null)
            return;

        logger.LogInformation("leo: logging in");
        try
        {
            await page.Locator("input[name=login]").FillAsync(credentials.Username, new() { Timeout = 15_000 });
            await page.Locator("input[name=password]").FillAsync(credentials.Password);
            await page.Locator("input[name=password]").PressAsync("Enter");
        }
        catch (TimeoutException)
        {
            throw new InvalidOperationException("leo: the login form did not appear (page changed).");
        }

        for (var i = 0; i < 15; i++)
        {
            ct.ThrowIfCancellationRequested();
            await page.WaitForTimeoutAsync(1000);
            if (await GetTokenAsync(page) is not null)
                return;
        }
        throw new InvalidOperationException("leo: login failed; check Portals:leo:Username and :Password.");
    }

    private static async Task<string?> GetTokenAsync(IPage page)
    {
        var answer = await FetchAsync(page, $"{Api}/refreshToken.php", null, null);
        return answer.Status == 200 ? ParseToken(answer.Text) : null;
    }

    // ---- API ------------------------------------------------------------------------------------------------------

    public sealed record LeoBill(string Id, DateTimeOffset Date);

    /// <summary>The bearer token of a logged-in session, otherwise null.</summary>
    public static string? ParseToken(string xml) =>
        Parse(xml) is { } info && (string?)info.Attribute("logedon") == "true" && (string?)info.Element("token") is { Length: > 0 } token
            ? token.Trim()
            : null;

    /// <summary>The completed payments, each of which has an invoice; null when the answer has no list of them.</summary>
    public static IReadOnlyList<LeoBill>? ParseBills(string xml)
    {
        if (Parse(xml)?.Descendants("transactionlisting").FirstOrDefault() is not { } listing)
            return null;
        var bills = new List<LeoBill>();
        foreach (var transaction in listing.Descendants("transaction"))
        {
            if ((string?)transaction.Attribute("id") is { Length: > 0 } id
                && (string?)transaction.Element("success") == "1"
                && long.TryParse((string?)transaction.Element("date"), NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
                bills.Add(new LeoBill(id, NoonInBerlin(DateTimeOffset.FromUnixTimeSeconds(seconds))));
        }
        return bills;
    }

    private static XElement? Parse(string xml)
    {
        try
        {
            return XDocument.Parse(xml).Root;
        }
        catch (XmlException)
        {
            return null;
        }
    }

    /// <summary>LEO dates a payment midnight German time; noon keeps the day the same in UTC, which the store files by.</summary>
    private static DateTimeOffset NoonInBerlin(DateTimeOffset time)
    {
        var noon = TimeZoneInfo.ConvertTime(time, Berlin).Date.AddHours(12);
        return new DateTimeOffset(noon, Berlin.GetUtcOffset(noon));
    }

    /// <summary>All calls are POSTs from inside the page, as the site makes them.</summary>
    private static Task<FetchResult> FetchAsync(IPage page, string url, string? token, string? form) =>
        page.EvaluateAsync<FetchResult>(FetchScript, new { url, token, form });

    // Playwright fills this by property name and needs a parameterless constructor.
    private sealed class FetchResult
    {
        public int Status { get; set; }
        public string? Base64 { get; set; }

        public byte[] Content => Base64 is { Length: > 0 } b64 ? Convert.FromBase64String(b64) : [];
        public string Text => System.Text.Encoding.UTF8.GetString(Content);
    }

    private const string FetchScript = """
        async ({ url, token, form }) => {
          const headers = {};
          if (token) headers.authorization = 'Bearer ' + token;
          if (form) headers['content-type'] = 'application/x-www-form-urlencoded';
          const r = await fetch(url, { method: 'POST', credentials: 'include', headers, body: form ?? undefined });
          const bytes = new Uint8Array(await r.arrayBuffer());
          let binary = '';
          for (let i = 0; i < bytes.length; i += 0x8000) binary += String.fromCharCode(...bytes.subarray(i, i + 0x8000));
          return { status: r.status, base64: btoa(binary) };
        }
        """;
}
