using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;

namespace BillCrawler.Infrastructure.Portals.Congstar;

/// <summary>
/// congstar (Telekom brand). There is no public API and the invoice mails carry no PDF. The website's invoice page
/// (after login) reads a JSON API on www.congstar.de that works with the login cookies:
/// <c>GET /customer-bills-api/v2/bills?type=monthly</c> lists the invoices, <c>GET /customer-bills-api/v2/pdf/{id}</c>
/// returns one PDF. The crawler logs in with the browser and then calls that API in the same browser context.
/// </summary>
/// <remarks>
/// Login is congstar's Keycloak (<c>sso.congstar.de/realms/congstar</c>, confidential client <c>web-congstar</c>, so
/// no password grant): username, then password, then "Identität bestätigen" (code by SMS, six digits).
/// The access cookie lives ~5 minutes and the refresh cookie ~1 hour, so most runs need a new SMS code.
/// </remarks>
public sealed partial class CongstarCrawler(ISecondFactorPrompt secondFactor, ILogger<CongstarCrawler> logger) : IPortalCrawler
{
    private const string SsoHost = "sso.congstar.de";
    private const string ApiBase = "https://www.congstar.de/customer-bills-api/v2";
    private static readonly string[] BillTypes = ["monthly", "installment-plans"];

    public string Name => "congstar";
    public string VendorDomain => "congstar.de";
    public Uri StartUrl { get; } = new("https://www.congstar.de/hilfe-service/meine-rechnungen/");

    public async IAsyncEnumerable<PortalDownload> DownloadInvoicesAsync(IPage page, PortalCredentials credentials, DateTimeOffset since,
        [EnumeratorCancellation] CancellationToken ct)
    {
        await EnsureLoggedInAsync(page, credentials, ct);

        foreach (var type in BillTypes)
        {
            var bills = await GetBillsAsync(page, type);
            logger.LogInformation("congstar: {Count} {Type} bill(s)", bills.Count, type);
            foreach (var bill in bills)
            {
                ct.ThrowIfCancellationRequested();
                var issued = bill.IssuedAt;
                if (issued is { } d && d < since)
                    continue;

                var response = await page.Context.APIRequest.GetAsync($"{ApiBase}/pdf/{Uri.EscapeDataString(bill.Id)}", Request());
                var body = await response.BodyAsync();
                if (!response.Ok || !body.AsSpan().StartsWith("%PDF"u8))
                {
                    logger.LogWarning("congstar: bill {Number} gave HTTP {Status}, no PDF", bill.Number, response.Status);
                    continue;
                }
                var fileName = FileNameFrom(response.Headers.GetValueOrDefault("content-disposition"))
                               ?? $"congstar_{bill.Number ?? bill.Id}.pdf";
                yield return new PortalDownload(bill.Number ?? bill.Id, issued, fileName, body);
            }
        }
    }

    public async Task EnsureLoggedInAsync(IPage page, PortalCredentials credentials, CancellationToken ct)
    {
        var host = Uri.TryCreate(page.Url, UriKind.Absolute, out var current) ? current.Host : "";
        if (host != StartUrl.Host && host != SsoHost)
            await page.GotoAsync(StartUrl.ToString());
        await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
        if (new Uri(page.Url).Host == SsoHost)
            await LoginAsync(page, credentials, ct);
        await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
    }

    private async Task<IReadOnlyList<CongstarBill>> GetBillsAsync(IPage page, string type)
    {
        var response = await page.Context.APIRequest.GetAsync($"{ApiBase}/bills?type={type}", Request());
        if (response.Status is 401 or 403)
            throw new InvalidOperationException($"congstar: the bills API refused the session (HTTP {response.Status}). Log in again with `portals record congstar`.");
        if (!response.Ok)
            throw new InvalidOperationException($"congstar: the bills API answered HTTP {response.Status}.");
        return ParseBills(await response.TextAsync());
    }

    private APIRequestContextOptions Request() => new()
    {
        Headers = new Dictionary<string, string> { ["Accept"] = "application/json, application/pdf", ["Referer"] = StartUrl.ToString() },
        FailOnStatusCode = false,
    };

    private async Task LoginAsync(IPage page, PortalCredentials credentials, CancellationToken ct)
    {
        logger.LogInformation("congstar: logging in");
        // The SSO may remember the user and start at the password page.
        if (await page.Locator("#username").IsVisibleAsync())
        {
            await page.FillAsync("#username", credentials.Username);
            await page.ClickAsync("#kc-login");
        }
        var password = page.Locator("#password");
        await password.WaitForAsync(new LocatorWaitForOptions { Timeout = 15_000 });
        await password.FillAsync(credentials.Password);
        await page.ClickAsync("#kc-login");
        await page.WaitForLoadStateAsync(LoadState.NetworkIdle);

        if (new Uri(page.Url).Host == SsoHost)
            await ConfirmIdentityAsync(page, ct);

        try
        {
            await page.WaitForURLAsync(url => new Uri(url).Host != SsoHost, new PageWaitForURLOptions { Timeout = 30_000 });
        }
        catch (TimeoutException)
        {
            throw new InvalidOperationException($"congstar: login did not finish: {await ErrorTextAsync(page) ?? "still on the login page"}");
        }
    }

    /// <summary>"Identität bestätigen": request a code by SMS, ask the user for it, submit it.</summary>
    private async Task ConfirmIdentityAsync(IPage page, CancellationToken ct)
    {
        var request = page.Locator("input[type=submit][value='Code anfordern'], button:has-text('Code anfordern')");
        if (await request.CountAsync() > 0 && await request.First.IsVisibleAsync())
        {
            await request.First.ClickAsync();
            await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
        }

        var firstDigit = page.Locator("#otp-input-0");
        if (await firstDigit.CountAsync() == 0)
        {
            if (await ErrorTextAsync(page) is { } error)
                throw new InvalidOperationException($"congstar: login failed: {error}");
            return; // no second factor asked
        }

        for (var attempt = 1; ; attempt++)
        {
            var hint = await page.Locator("main, form, body").First.InnerTextAsync();
            var message = SentenceWith(hint, "Bestätigungscode") ?? "Bestätigungscode per SMS";
            var code = new string((await secondFactor.AskForCodeAsync(Name, message, ct)).Where(char.IsAsciiDigit).ToArray());
            if (code.Length != 6)
                throw new InvalidOperationException("congstar: the code has 6 digits.");

            for (var i = 0; i < 6; i++)
                await page.Locator($"#otp-input-{i}").FillAsync(code[i].ToString());
            await page.Locator("#otpCode").EvaluateAsync("(el, code) => el.value = code", code);
            await page.Locator("input[type=submit][value='Abschicken'], button:has-text('Abschicken')").First.ClickAsync();
            await page.WaitForLoadStateAsync(LoadState.NetworkIdle);

            if (new Uri(page.Url).Host != SsoHost || await firstDigit.CountAsync() == 0)
                return;
            var error = await ErrorTextAsync(page);
            if (attempt >= 3)
                throw new InvalidOperationException($"congstar: code not accepted: {error ?? "unknown error"}");
            logger.LogWarning("congstar: code not accepted ({Error}), asking again", error);
        }
    }

    private static async Task<string?> ErrorTextAsync(IPage page)
    {
        var texts = await page.Locator(".alert, [role=alert], .kc-feedback-text, [id^=input-error], .error-message").AllInnerTextsAsync();
        var text = string.Join(" ", texts.Select(t => t.Trim()).Where(t => t.Length > 0));
        return text.Length > 0 ? text : null;
    }

    private static string? SentenceWith(string text, string word) =>
        Regex.Split(text, @"(?<=[.!?])\s+|\n+").Select(s => s.Trim()).FirstOrDefault(s => s.Contains(word, StringComparison.OrdinalIgnoreCase));

    // ---- API data -------------------------------------------------------------------------------------------------

    public sealed record CongstarBill(
        [property: JsonPropertyName("id")] string Id,
        [property: JsonPropertyName("month")] string? Month,
        [property: JsonPropertyName("number")] string? Number,
        [property: JsonPropertyName("dateIssued")] string? DateIssued,
        [property: JsonPropertyName("amount")] decimal? Amount,
        [property: JsonPropertyName("type")] string? Type)
    {
        /// <summary><c>dateIssued</c> ("15.12.2026") as midnight UTC.</summary>
        public DateTimeOffset? IssuedAt =>
            DateTime.TryParseExact(DateIssued, "dd.MM.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
                ? new DateTimeOffset(d, TimeSpan.Zero)
                : null;
    }

    private sealed record BillsResponse([property: JsonPropertyName("bills")] List<CongstarBill>? Bills);

    public static IReadOnlyList<CongstarBill> ParseBills(string json) =>
        JsonSerializer.Deserialize<BillsResponse>(json)?.Bills ?? [];

    /// <summary>File name from <c>Content-Disposition</c>; congstar sends <c>….pdf.pdf</c>, which is cut to one <c>.pdf</c>.</summary>
    public static string? FileNameFrom(string? contentDisposition)
    {
        if (contentDisposition is null || FileNameParameter().Match(contentDisposition) is not { Success: true } m)
            return null;
        var name = Path.GetFileName(m.Groups[1].Value.Trim());
        while (name.EndsWith(".pdf.pdf", StringComparison.OrdinalIgnoreCase))
            name = name[..^4];
        return name.Length > 0 ? name : null;
    }

    [GeneratedRegex("""filename\*?=(?:UTF-8'')?"?([^";]+)"?""", RegexOptions.IgnoreCase)]
    private static partial Regex FileNameParameter();
}
