using System.Globalization;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BillCrawler.Core.Shared.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;
using UglyToad.PdfPig;

namespace BillCrawler.Infrastructure.Portals.Tesla;

/// <summary>
/// Tesla account (<c>www.tesla.com/teslaaccount</c>): the monthly Premium Connectivity invoices (and FSD subscription
/// invoices, when there are any), the Supercharger invoices of charging exports, and the invoices of Tesla Shop orders. Tesla sends no invoice mails. The account pages read a JSON API on
/// www.tesla.com that works with the login cookies: <c>oxp-bff-api/user-orders</c> lists the cars (reservation number
/// <c>rn</c>), <c>ownership/oxp-bff-api/documents?rn=</c> lists their invoices, <c>ownership/invoice/{id}?rn=</c> gives
/// one PDF. The crawler calls that API from inside the logged-in page.
/// </summary>
/// <remarks>
/// The login on <c>auth.tesla.com</c> asks for an hCaptcha on the e-mail and password steps and then for the code of an
/// authenticator app, so it needs a person at a visible browser (<c>portals record tesla</c> or
/// <c>portals run tesla --headed</c>): the crawler fills e-mail and password, the person solves the captcha and enters the
/// code. The session cookies last about two days; a headless run within that time needs no login.
/// <para>Supercharger invoices are not listed in the account pages. The app exports them on request: a mail "Ihre
/// Ladegebühr-Abrechnungen sind abrufbereit" links (through <c>link.tesla.com</c>) to
/// <c>/teslaaccount/invoices/charging/{documentId}</c>, valid for 72 hours, whose page loads a ZIP from
/// <c>/teslaaccount/invoices/api/charging/download-invoices?documentId=</c> with one folder per charging session
/// (<c>{sessionId}/{invoiceNo}_DE-DE.pdf</c>). The crawler fetches that ZIP for each stored export mail with a live link
/// and stores each PDF as its own item, dated by its "Rechnungsdatum".</para>
/// <para>Shop orders are on <c>shop.tesla.com</c>, which has its own session: <c>/api/web/auth/login</c> gets one from the
/// account login without asking anything. <c>/api/web/account/orders</c> lists the orders, <c>orders/lookup</c> names the
/// invoices of one (<c>invoiceData[].dms_ref_id</c>), <c>orders/invoice</c> gives the PDF.</para>
/// <para>Invoices of service visits are neither in the account pages nor in the shop, only in the Tesla app.</para>
/// <para>Akamai on www.tesla.com answers "Access Denied" to a browser that says "HeadlessChrome"; the runner sends a
/// desktop Chrome user agent.</para>
/// </remarks>
public sealed partial class TeslaCrawler(IDocumentStore store, ILogger<TeslaCrawler> logger) : IPortalCrawler
{
    private const string AuthHost = "auth.tesla.com";
    private const string Base = "https://www.tesla.com";
    private const string ShopBase = "https://shop.tesla.com";
    private static readonly TimeSpan LoginTimeout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan ExportLinkLifetime = TimeSpan.FromHours(72);
    /// <summary>How long after the order an invoice may come (the shop bills on shipping).</summary>
    private static readonly TimeSpan ShopInvoiceDelay = TimeSpan.FromDays(60);
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    /// <summary>The invoice lists of the documents answer that hold monthly subscription invoices.</summary>
    private static readonly string[] InvoiceLists = ["premiumConnectivityInvoice", "fsdSubscriptionInvoice"];

    public string Name => "tesla";
    public string VendorDomain => "tesla.com";
    public Uri StartUrl { get; } = new($"{Base}/de_DE/teslaaccount");

    // The mails are a sign-up confirmation and charging exports, never the announcement of one invoice.
    public bool FilesUnderVendorMails => false;

    public async IAsyncEnumerable<PortalDownload> DownloadInvoicesAsync(IPage page, PortalCredentials credentials, DateTimeOffset since,
        [EnumeratorCancellation] CancellationToken ct)
    {
        await EnsureLoggedInAsync(page, credentials, ct);

        var cars = ParseReservationNumbers(await GetJsonAsync(page, $"{Base}/teslaaccount/oxp-bff-api/user-orders"));
        foreach (var rn in cars)
        {
            var invoices = ParseInvoices(await GetJsonAsync(page, $"{Base}/de_de/teslaaccount/ownership/oxp-bff-api/documents?rn={Uri.EscapeDataString(rn)}"));
            logger.LogInformation("tesla: {Count} subscription invoice(s) for {Rn}", invoices.Count, rn);
            foreach (var invoice in invoices.Where(i => i.Date >= since))
            {
                ct.ThrowIfCancellationRequested();
                var url = $"{Base}/de_de/teslaaccount/ownership/invoice/{Uri.EscapeDataString(invoice.Id)}?rn={Uri.EscapeDataString(rn)}";
                var pdf = await page.EvaluateAsync<PdfResult>(FetchPdfScript, url);
                var body = pdf.Base64 is { Length: > 0 } b64 ? Convert.FromBase64String(b64) : [];
                if (!body.AsSpan().StartsWith("%PDF"u8))
                {
                    logger.LogWarning("tesla: invoice {Invoice} gave HTTP {Status}, no PDF", invoice.Id, pdf.Status);
                    continue;
                }
                var fileName = FileNameFrom(pdf.Disposition) ?? $"Tesla_{invoice.Date:yyyy-MM-dd}.pdf";
                yield return new PortalDownload(invoice.Id, invoice.Date, fileName, body);
            }
        }

        await foreach (var download in DownloadChargingExportsAsync(page, ct))
            yield return download;

        // Last: it leaves www.tesla.com, whose API the parts above call from inside the page.
        await foreach (var download in DownloadShopInvoicesAsync(page, credentials, since, ct))
            yield return download;
    }

    /// <summary>The invoices of the orders in the Tesla Shop (accessories, spare parts).</summary>
    private async IAsyncEnumerable<PortalDownload> DownloadShopInvoicesAsync(IPage page, PortalCredentials credentials, DateTimeOffset since,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var email = await EnsureShopSessionAsync(page, credentials, ct);

        var orders = new List<ShopOrder>();
        for (int number = 1, pages = 1; number <= pages; number++)
        {
            ct.ThrowIfCancellationRequested();
            var answer = await GetJsonAsync(page, $"{ShopBase}/api/web/account/orders?page={number}&locale=de_DE");
            var found = ParseShopOrders(answer);
            orders.AddRange(found);
            pages = answer["pagination"]?["pages"]?.GetValue<int>() ?? 1;
            if (found.Count > 0 && found.All(o => o.Date < since - ShopInvoiceDelay)) // newest first
                break;
        }
        var wanted = orders.Where(o => o.Date >= since - ShopInvoiceDelay).ToList();
        logger.LogInformation("tesla: {Count} shop order(s) to look at, {Total} listed", wanted.Count, orders.Count);

        foreach (var order in wanted)
        {
            ct.ThrowIfCancellationRequested();
            var lookup = await page.EvaluateAsync<JsonResult>(PostJsonScript, new
            {
                url = $"{ShopBase}/api/web/orders/lookup?locale=de_DE",
                body = new { orderNumber = order.Number, email },
            });
            if (lookup.Status != 200 || JsonNode.Parse(lookup.Text ?? "") is not { } details)
            {
                logger.LogWarning("tesla: shop order {Order} gave HTTP {Status}", order.Number, lookup.Status);
                continue;
            }

            foreach (var id in ParseShopInvoiceIds(details))
            {
                var pdf = await page.EvaluateAsync<PdfResult>(PostPdfScript, new
                {
                    url = $"{ShopBase}/api/web/orders/invoice?locale=de_DE",
                    body = new { orderNumber = order.Number, email, dmsRefId = id },
                });
                var content = pdf.Base64 is { Length: > 0 } b64 ? Convert.FromBase64String(b64) : [];
                if (!content.AsSpan().StartsWith("%PDF"u8))
                {
                    logger.LogWarning("tesla: invoice {Invoice} of shop order {Order} gave HTTP {Status}, no PDF", id, order.Number, pdf.Status);
                    continue;
                }
                var date = InvoiceDateOf(content) ?? order.Date;
                if (date >= since)
                    yield return new PortalDownload(id, date, FileNameFrom(pdf.Disposition) ?? $"Tesla_Shop_{order.Number}.pdf", content);
            }
        }
    }

    /// <summary>Opens the shop and signs in to it with the account's login. Returns the account's e-mail address, which the
    /// order requests need.</summary>
    private async Task<string> EnsureShopSessionAsync(IPage page, PortalCredentials credentials, CancellationToken ct)
    {
        await page.GotoAsync($"{ShopBase}/de_de/orders");
        if (ShopEmail(await GetJsonAsync(page, $"{ShopBase}/api/web/session")) is { } known)
            return known;

        await page.GotoAsync($"{ShopBase}/api/web/auth/login?return_to=%2Fde_de%2Forders");
        // auth.tesla.com passes a logged-in browser on by itself, after its page has loaded.
        for (var i = 0; i < 20 && new Uri(page.Url).Host == AuthHost; i++)
        {
            ct.ThrowIfCancellationRequested();
            await page.WaitForTimeoutAsync(500);
        }
        if (new Uri(page.Url).Host == AuthHost)
            await EnsureLoggedInAsync(page, credentials, ct);
        await page.WaitForLoadStateAsync(LoadState.Load);
        return ShopEmail(await GetJsonAsync(page, $"{ShopBase}/api/web/session"))
            ?? throw new InvalidOperationException("tesla: the shop did not accept the account's login.");
    }

    /// <summary>The Supercharger invoices of the stored export mails whose download link still works.</summary>
    private async IAsyncEnumerable<PortalDownload> DownloadChargingExportsAsync(IPage page, [EnumeratorCancellation] CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var mails = await store.ListAsync(now - ExportLinkLifetime, null, ct)
            .Where(d => d.Kind == DocumentKind.MailBody && IsChargingExportMail(d.Source))
            .ToListAsync(ct);
        logger.LogInformation("tesla: {Count} charging export mail(s) from the last 72 hours", mails.Count);

        foreach (var mail in mails.OrderBy(m => m.Source.ReceivedAt))
        {
            ct.ThrowIfCancellationRequested();
            if (FindDownloadLink(await File.ReadAllTextAsync(mail.FilePath, ct)) is not { } link)
            {
                logger.LogWarning("tesla: no download link in \"{Subject}\" of {Received:g}", mail.Source.Subject, mail.Source.ReceivedAt);
                continue;
            }
            if (await ResolveDocumentIdAsync(page, link) is not { } documentId)
            {
                logger.LogWarning("tesla: the download link of {Received:g} leads nowhere known", mail.Source.ReceivedAt);
                continue;
            }

            var zip = await page.EvaluateAsync<PdfResult>(FetchPdfScript,
                $"{Base}/teslaaccount/invoices/api/charging/download-invoices?documentId={Uri.EscapeDataString(documentId)}");
            var bytes = zip.Base64 is { Length: > 0 } b64 ? Convert.FromBase64String(b64) : [];
            if (zip.Status != 200 || !bytes.AsSpan().StartsWith("PK"u8))
            {
                logger.LogWarning("tesla: charging export {Document} gave HTTP {Status}, no ZIP (the link lasts 72 hours)", documentId, zip.Status);
                continue;
            }

            var invoices = ReadChargingZip(bytes);
            logger.LogInformation("tesla: {Count} charging invoice(s) in export {Document}", invoices.Count, documentId);
            foreach (var invoice in invoices)
                yield return new PortalDownload(invoice.SessionId, invoice.Date ?? mail.Source.ReceivedAt, invoice.FileName, invoice.Content);
        }
    }

    public static bool IsChargingExportMail(SourceInfo source) =>
        source.SourceType == "mail"
        && NotificationMailMatcher.IsFromDomain(source.Sender, "tesla.com")
        && source.Subject is { } subject
        && (subject.Contains("Ladegebühr-Abrechnungen", StringComparison.OrdinalIgnoreCase)
            || subject.Contains("charging invoices", StringComparison.OrdinalIgnoreCase));

    /// <summary>The link of the "Herunterladen" button (a <c>link.tesla.com</c> click redirect).</summary>
    public static Uri? FindDownloadLink(string mailHtml)
    {
        foreach (Match anchor in AnchorPattern().Matches(mailHtml))
        {
            var text = System.Net.WebUtility.HtmlDecode(TagPattern().Replace(anchor.Groups["text"].Value, " ")).Trim();
            if ((text.Contains("Herunterladen", StringComparison.OrdinalIgnoreCase) || text.Contains("Download", StringComparison.OrdinalIgnoreCase))
                && Uri.TryCreate(System.Net.WebUtility.HtmlDecode(anchor.Groups["href"].Value), UriKind.Absolute, out var url))
                return url;
        }
        return null;
    }

    /// <summary>Follows the click redirect to <c>/teslaaccount/invoices/charging/{documentId}</c>.</summary>
    private static async Task<string?> ResolveDocumentIdAsync(IPage page, Uri link)
    {
        if (DocumentIdFrom(link) is { } direct)
            return direct;
        var response = await page.Context.APIRequest.GetAsync(link.ToString(), new() { MaxRedirects = 0, FailOnStatusCode = false });
        return response.Headers.TryGetValue("location", out var location) && Uri.TryCreate(link, location, out var target)
            ? DocumentIdFrom(target)
            : null;
    }

    public static string? DocumentIdFrom(Uri url)
    {
        var match = DocumentIdPattern().Match(url.AbsolutePath);
        return match.Success ? match.Groups["id"].Value : null;
    }

    public sealed record ChargingInvoice(string SessionId, DateTimeOffset? Date, string FileName, byte[] Content);

    /// <summary>The PDFs of a charging export, one folder per session: <c>{sessionId}/{invoiceNo}_DE-DE.pdf</c>.</summary>
    public static IReadOnlyList<ChargingInvoice> ReadChargingZip(byte[] zip)
    {
        using var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
        var invoices = new List<ChargingInvoice>();
        foreach (var entry in archive.Entries.Where(e => e.FullName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)))
        {
            using var stream = entry.Open();
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            var content = buffer.ToArray();
            var fileName = Path.GetFileName(entry.FullName);
            var folder = Path.GetDirectoryName(entry.FullName)?.Replace('\\', '/').Split('/').LastOrDefault(f => f.Length > 0);
            invoices.Add(new ChargingInvoice(folder ?? Path.GetFileNameWithoutExtension(fileName), InvoiceDateOf(content), fileName, content));
        }
        return invoices;
    }

    /// <summary>"Rechnungsdatum 2026/05/29" (or "Invoice Date") from the PDF's text; null when it cannot be read.</summary>
    public static DateTimeOffset? InvoiceDateOf(byte[] pdf)
    {
        try
        {
            using var document = PdfDocument.Open(pdf);
            var text = string.Join(" ", document.GetPages().Take(1).Select(p => p.Text));
            return InvoiceDateFromText(text);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static DateTimeOffset? InvoiceDateFromText(string text)
    {
        var match = InvoiceDatePattern().Match(text);
        if (!match.Success)
            return null;
        var date = new DateTime(int.Parse(match.Groups["y"].Value, CultureInfo.InvariantCulture),
            int.Parse(match.Groups["m"].Value, CultureInfo.InvariantCulture), int.Parse(match.Groups["d"].Value, CultureInfo.InvariantCulture));
        return new DateTimeOffset(date, Berlin.GetUtcOffset(date));
    }

    [GeneratedRegex("""<a\b[^>]*\bhref="(?<href>[^"]+)"[^>]*>(?<text>.*?)</a>""", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex AnchorPattern();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex TagPattern();

    [GeneratedRegex("/invoices/charging/(?<id>[0-9a-fA-F-]{36})")]
    private static partial Regex DocumentIdPattern();

    [GeneratedRegex(@"(?:Rechnungsdatum|Invoice\s*Date)\s*(?<y>\d{4})/(?<m>\d{2})/(?<d>\d{2})", RegexOptions.IgnoreCase)]
    private static partial Regex InvoiceDatePattern();

    public async Task EnsureLoggedInAsync(IPage page, PortalCredentials credentials, CancellationToken ct)
    {
        var host = Uri.TryCreate(page.Url, UriKind.Absolute, out var current) ? current.Host : "";
        if (host != StartUrl.Host && host != AuthHost)
            await page.GotoAsync(StartUrl.ToString());
        await page.WaitForLoadStateAsync(LoadState.Load); // never network-idle: analytics keep calling
        if (new Uri(page.Url).Host != AuthHost)
            return;

        if (credentials.Headless)
            throw new InvalidOperationException(
                "tesla: the session has expired and Tesla's login needs a captcha and the authenticator code. "
                + "Log in in a visible browser: `portals run tesla --headed` or `portals record tesla`.");

        logger.LogInformation("tesla: logging in");
        Console.WriteLine("tesla: solve the captcha and enter the authenticator code in the browser window.");
        var deadline = DateTimeOffset.UtcNow + LoginTimeout;
        bool identityFilled = false, passwordFilled = false;
        while (new Uri(page.Url).Host == AuthHost)
        {
            ct.ThrowIfCancellationRequested();
            if (DateTimeOffset.UtcNow > deadline)
                throw new InvalidOperationException("tesla: login did not finish within 5 minutes.");
            if (credentials.Username.Length > 0 && !identityFilled && await FillAsync(page, "input[name=identity]", credentials.Username))
                identityFilled = true;
            if (credentials.Password.Length > 0 && !passwordFilled && await FillAsync(page, "input[name=password]", credentials.Password))
                passwordFilled = true;
            await page.WaitForTimeoutAsync(1000);
        }
        await page.WaitForLoadStateAsync(LoadState.Load); // never network-idle: analytics keep calling
    }

    /// <summary>Fills and submits a visible, empty login field; false when it is not shown.</summary>
    private static async Task<bool> FillAsync(IPage page, string selector, string value)
    {
        var input = page.Locator(selector);
        if (await input.CountAsync() == 0 || !await input.First.IsVisibleAsync() || await input.First.InputValueAsync() != "")
            return false;
        await input.First.FillAsync(value);
        await input.First.PressAsync("Enter");
        return true;
    }

    private async Task<JsonNode> GetJsonAsync(IPage page, string url)
    {
        var result = await page.EvaluateAsync<JsonResult>(FetchJsonScript, url);
        if (result.Status is 401 or 403)
            throw new InvalidOperationException($"tesla: the account API refused the session (HTTP {result.Status}). Log in again with `portals run tesla --headed`.");
        if (result.Status != 200 || JsonNode.Parse(result.Text ?? "") is not { } json)
            throw new InvalidOperationException($"tesla: {new Uri(url).AbsolutePath} answered HTTP {result.Status}.");
        if (json["success"]?.GetValue<bool>() == false)
            throw new InvalidOperationException($"tesla: {new Uri(url).AbsolutePath} failed: {json["message"]}");
        return json;
    }

    // ---- API ------------------------------------------------------------------------------------------------------

    public sealed record TeslaInvoice(string Id, DateTimeOffset Date);

    /// <summary>The reservation numbers (<c>rn</c>) of the account's cars, from <c>user-orders</c>.</summary>
    public static IReadOnlyList<string> ParseReservationNumbers(JsonNode response) =>
        response["data"]?["vehicleList"]?.AsArray()
            .Select(v => v?["rn"]?.GetValue<string>())
            .OfType<string>()
            .Where(rn => rn.Length > 0)
            .Distinct()
            .ToList() ?? [];

    public sealed record ShopOrder(string Number, DateTimeOffset Date);

    /// <summary>The orders on one page of the shop's order history.</summary>
    public static IReadOnlyList<ShopOrder> ParseShopOrders(JsonNode response)
    {
        var orders = new List<ShopOrder>();
        foreach (var order in response["orders"] as JsonArray ?? [])
        {
            if (order?["orderNumber"]?.GetValue<string>() is { Length: > 0 } number
                && DateTimeOffset.TryParse(order["createdAt"]?.GetValue<string>(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date))
                orders.Add(new ShopOrder(number, date));
        }
        return orders;
    }

    /// <summary>The ids of an order's invoices; none while nothing has been billed.</summary>
    public static IReadOnlyList<string> ParseShopInvoiceIds(JsonNode order) =>
        (order["invoiceData"] as JsonArray ?? [])
            .Select(i => i?["dms_ref_id"]?.GetValue<string>())
            .OfType<string>()
            .Where(id => id.Length > 0)
            .Distinct()
            .ToList();

    /// <summary>The e-mail address of a signed-in shop session, otherwise null.</summary>
    public static string? ShopEmail(JsonNode session) =>
        session["authenticated"]?.GetValue<bool>() == true && session["profile"]?["emailId"]?.GetValue<string>() is { Length: > 0 } email
            ? email
            : null;

    /// <summary>The subscription invoices from the <c>documents</c> answer, newest first.</summary>
    public static IReadOnlyList<TeslaInvoice> ParseInvoices(JsonNode response)
    {
        var data = response["data"];
        var invoices = new List<TeslaInvoice>();
        foreach (var list in InvoiceLists)
        {
            if (data?[list] is not JsonArray items)
                continue;
            foreach (var item in items)
            {
                if (item?["invoiceId"]?.GetValue<string>() is not { Length: > 0 } id
                    || item["invoiceDate"]?.GetValue<string>() is not { } text
                    || !DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                    continue;
                // The account shows the times in German local time.
                invoices.Add(new TeslaInvoice(id, new DateTimeOffset(date, Berlin.GetUtcOffset(date))));
            }
        }
        return invoices.DistinctBy(i => i.Id).OrderByDescending(i => i.Date).ToList();
    }

    /// <summary>"4020D0006560350_DE-DE.pdf" from <c>inline;filename=4020D0006560350_DE-DE.pdf</c>.</summary>
    public static string? FileNameFrom(string? disposition)
    {
        var match = FileNamePattern().Match(disposition ?? "");
        return match.Success ? Path.GetFileName(match.Groups["name"].Value.Trim()) is { Length: > 0 } name ? name : null : null;
    }

    [GeneratedRegex("""filename\*?=(?:UTF-8'')?"?(?<name>[^";]+)"?""", RegexOptions.IgnoreCase)]
    private static partial Regex FileNamePattern();

    // Playwright fills these by property name and needs a parameterless constructor.
    private sealed class JsonResult
    {
        public int Status { get; set; }
        public string? Text { get; set; }
    }

    private sealed class PdfResult
    {
        public int Status { get; set; }
        public string? Disposition { get; set; }
        public string? Base64 { get; set; }
    }

    private const string FetchJsonScript = """
        async url => {
          const r = await fetch(url, { credentials: 'include', headers: { accept: 'application/json' } });
          return { status: r.status, text: await r.text() };
        }
        """;

    private const string PostJsonScript = """
        async ({ url, body }) => {
          const r = await fetch(url, { method: 'POST', credentials: 'include', body: JSON.stringify(body),
            headers: { accept: 'application/json', 'content-type': 'application/json' } });
          return { status: r.status, text: await r.text() };
        }
        """;

    private const string PostPdfScript = """
        async ({ url, body }) => {
          const r = await fetch(url, { method: 'POST', credentials: 'include', body: JSON.stringify(body),
            headers: { accept: 'application/pdf', 'content-type': 'application/json' } });
          const bytes = new Uint8Array(await r.arrayBuffer());
          let binary = '';
          for (let i = 0; i < bytes.length; i += 0x8000) binary += String.fromCharCode(...bytes.subarray(i, i + 0x8000));
          return { status: r.status, disposition: r.headers.get('content-disposition'), base64: btoa(binary) };
        }
        """;

    private const string FetchPdfScript = """
        async url => {
          const r = await fetch(url, { credentials: 'include' });
          const bytes = new Uint8Array(await r.arrayBuffer());
          let binary = '';
          for (let i = 0; i < bytes.length; i += 0x8000) binary += String.fromCharCode(...bytes.subarray(i, i + 0x8000));
          return { status: r.status, disposition: r.headers.get('content-disposition'), base64: btoa(binary) };
        }
        """;
}
