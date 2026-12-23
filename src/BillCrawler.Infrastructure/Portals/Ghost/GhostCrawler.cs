using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BillCrawler.Core.Features.Mail;
using BillCrawler.Core.Shared.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;

namespace BillCrawler.Infrastructure.Portals.Ghost;

/// <summary>
/// Ghost(Pro), the hosting of a Ghost blog. Ghost sends no invoice mails; the invoices are only in the site's own
/// Ghost Admin (Settings → Ghost(Pro) → Billing history), which embeds the billing app from <c>billing.ghost.org</c>.
/// Each invoice there is a Stripe hosted invoice page with a PDF link.
/// </summary>
/// <remarks>
/// The crawler makes the same calls as Ghost Admin and the billing app, without clicking through pages:
/// <list type="number">
/// <item>Ghost Admin login: <c>POST /ghost/api/admin/session/</c>. A new device has to confirm a 6-digit code Ghost
/// mails to the owner (<c>Needs2FAError</c>, then <c>PUT /session/verify/</c>); the crawler reads it from the connected
/// mailbox and asks a person only when that fails. The session cookie lives six months.</item>
/// <item><c>GET /ghost/api/admin/identities/?audience=billing</c> gives a JWT for the billing app (valid 5 minutes).</item>
/// <item><c>billing.ghost.org/api/billing-session</c>, <c>get-subscription</c> (the billing user id) and
/// <c>get-invoices</c> (date, amount and Stripe hosted invoice link of each invoice).</item>
/// <item>Stripe's <c>invoicedata.stripe.com/invoice_pdf_file_url/{account}?secret=…</c> gives a presigned S3 link to
/// the PDF.</item>
/// </list>
/// Config: <c>Portals:ghost:SiteUrl</c> (the Ghost Admin address, e.g. <c>https://my-blog.ghost.io</c>) and the
/// owner's <c>Username</c> / <c>Password</c>.
/// </remarks>
public sealed partial class GhostCrawler(
    IConfiguration configuration,
    ISecondFactorPrompt secondFactor,
    MailedCodeReader mailedCodes,
    IDocumentStore store,
    ILogger<GhostCrawler> logger) : IPortalCrawler
{
    private const string BillingOrigin = "https://billing.ghost.org";
    private const string StripeOrigin = "https://invoice.stripe.com";

    /// <summary>How long to wait for the sign-in code mail before asking a person.</summary>
    private static readonly TimeSpan CodeMailTimeout = TimeSpan.FromMinutes(3);

    public string Name => "ghost";
    public string VendorDomain => "ghost.org";
    public Uri StartUrl => new(SiteUrl, "ghost/");

    /// <summary>The Ghost Admin address from <c>Portals:ghost:SiteUrl</c>, with a trailing slash.</summary>
    private Uri SiteUrl =>
        configuration["Portals:ghost:SiteUrl"] is { Length: > 0 } text
        && Uri.TryCreate(text.TrimEnd('/') + "/", UriKind.Absolute, out var url)
        && url.Scheme == Uri.UriSchemeHttps
            ? new Uri(url.GetLeftPart(UriPartial.Authority) + "/")
            : throw new InvalidOperationException("Portals:ghost:SiteUrl must be set to the site's Ghost Admin address, e.g. https://my-blog.ghost.io");

    public async IAsyncEnumerable<PortalDownload> DownloadInvoicesAsync(IPage page, PortalCredentials credentials, DateTimeOffset since,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var request = page.Context.APIRequest;
        await EnsureLoggedInAsync(page, credentials, ct);

        var admin = new AdminApi(request, SiteUrl);
        var billing = new BillingApi(request, await admin.BillingTokenAsync());
        await billing.PostAsync("billing-session", new { options = new { verbose = false } });
        var userId = ParseUserId(await billing.PostAsync("get-subscription", new { options = new { initialRequest = true } }))
                     ?? throw new InvalidOperationException("ghost: the billing app returned no user id.");
        var invoices = ParseInvoices(await billing.PostAsync("get-invoices", new { data = new { userId } }));
        logger.LogInformation("ghost: {Count} invoice(s) in the billing history", invoices.Count);

        var stored = await store.ListAsync(since.AddDays(-1), null, ct).ToListAsync(ct);
        var storedOrigins = stored.Select(d => d.Origin).OfType<string>().ToHashSet(StringComparer.Ordinal);

        foreach (var invoice in invoices.Where(i => i.Date >= since).OrderBy(i => i.Date))
        {
            ct.ThrowIfCancellationRequested();
            if (storedOrigins.Contains($"portal:{Name}:{invoice.Id}"))
                continue;
            if (PdfFileUrl(invoice.HostedUrl) is not { } pdfLink)
            {
                logger.LogWarning("ghost: invoice of {Date:d} has no Stripe invoice link", invoice.Date);
                continue;
            }

            var link = await request.GetAsync(pdfLink.ToString(), new()
            {
                Headers = new Dictionary<string, string> { ["Accept"] = "application/json", ["Origin"] = StripeOrigin, ["Referer"] = StripeOrigin + "/" },
                FailOnStatusCode = false,
            });
            var fileUrl = link.Ok ? JsonNode.Parse(await link.TextAsync())?["file_url"]?.GetValue<string>() : null;
            if (fileUrl is null)
            {
                logger.LogWarning("ghost: Stripe gave no PDF link for the invoice of {Date:d} (HTTP {Status})", invoice.Date, link.Status);
                continue;
            }

            var response = await request.GetAsync(fileUrl, new() { FailOnStatusCode = false });
            var body = await response.BodyAsync();
            if (!response.Ok || !body.AsSpan().StartsWith("%PDF"u8))
            {
                logger.LogWarning("ghost: the invoice of {Date:d} gave HTTP {Status}, no PDF", invoice.Date, response.Status);
                continue;
            }
            var fileName = FileNameFrom(response.Headers.GetValueOrDefault("content-disposition"))
                           ?? $"Ghost-Pro_Invoice_{invoice.Date:yyyy-MM-dd}.pdf";
            yield return new PortalDownload(invoice.Id, invoice.Date, fileName, body);
        }
    }

    /// <summary>
    /// Signs in to Ghost Admin unless the kept session is still valid. A new device needs the code Ghost mails to the
    /// owner: it is read from the connected mailbox, or asked for like an SMS code when that does not work.
    /// </summary>
    public async Task EnsureLoggedInAsync(IPage page, PortalCredentials credentials, CancellationToken ct)
    {
        var admin = new AdminApi(page.Context.APIRequest, SiteUrl);
        if (await admin.IsSignedInAsync())
            return;

        logger.LogInformation("ghost: logging in to {Site}", SiteUrl);
        var requestedAt = DateTimeOffset.UtcNow;
        var (status, answer) = await admin.SendAsync("POST", "session/", new { username = credentials.Username, password = credentials.Password });
        if (status is not (>= 200 and < 300))
        {
            var error = ParseError(answer);
            if (error?.Type != "Needs2FAError")
                throw new InvalidOperationException($"ghost: login refused (HTTP {status}): {error?.Message ?? "no reason given"}");

            logger.LogInformation("ghost: waiting up to {Minutes} minutes for the sign-in code mail", CodeMailTimeout.TotalMinutes);
            var code = await mailedCodes.WaitForCodeAsync(SignInCodeFrom, requestedAt, CodeMailTimeout, ct);
            if (code is null)
                code = new string((await secondFactor.AskForCodeAsync(Name, error.Context ?? error.Message, ct)).Where(char.IsAsciiDigit).ToArray());
            else
                logger.LogInformation("ghost: took the sign-in code from the mail");
            (status, answer) = await admin.SendAsync("PUT", "session/verify/", new { token = code });
            if (status is not (>= 200 and < 300))
                throw new InvalidOperationException($"ghost: the sign-in code was not accepted (HTTP {status}): {ParseError(answer)?.Message ?? "no reason given"}");
        }
        if (!await admin.IsSignedInAsync())
            throw new InvalidOperationException("ghost: still not signed in after login.");

        // portals record: show the signed-in admin instead of the login form
        if (Uri.TryCreate(page.Url, UriKind.Absolute, out var current) && current.Host == SiteUrl.Host)
            await page.ReloadAsync();
    }

    /// <summary>
    /// The code of Ghost's sign-in mail: from <c>{site}@ghost.io</c>, subject "770718 is your Ghost sign in verification
    /// code" (the body is in the site's language, "Anmeldebestätigung"). Null for any other mail.
    /// </summary>
    public static string? SignInCodeFrom(MailSummary mail)
    {
        if (!NotificationMailMatcher.IsFromDomain(mail.Sender, "ghost.io"))
            return null;
        foreach (var text in new[] { mail.Subject, mail.Preview })
        {
            if (text is not null && SignInCodeKeywords().IsMatch(text) && SixDigits().Match(text) is { Success: true } code)
                return code.Value;
        }
        return null;
    }

    [GeneratedRegex(@"verification code|sign[- ]in code|Bestätigungscode|Anmeldebestätigung", RegexOptions.IgnoreCase)]
    private static partial Regex SignInCodeKeywords();

    [GeneratedRegex(@"(?<!\d)\d{6}(?!\d)")]
    private static partial Regex SixDigits();

    // ---- parsing ---------------------------------------------------------------------------------------------------

    /// <summary>An entry in the billing history.</summary>
    /// <param name="Id">The invoice's timestamp; the list has no id, and Ghost bills at most once a second.</param>
    /// <param name="Amount">Amount paid in the plan's currency (USD).</param>
    /// <param name="HostedUrl">Stripe hosted invoice page, <c>https://invoice.stripe.com/i/{account}/{secret}?s=ap</c>.</param>
    public sealed record GhostInvoice(string Id, DateTimeOffset Date, decimal? Amount, string HostedUrl);

    public static IReadOnlyList<GhostInvoice> ParseInvoices(JsonNode response)
    {
        var invoices = new List<GhostInvoice>();
        foreach (var node in response["invoices"]?.AsArray() ?? [])
        {
            if (node?["url"]?.GetValue<string>() is not { Length: > 0 } url
                || !DateTimeOffset.TryParse(node["date"]?.GetValue<string>(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date))
                continue;
            var amount = node["paid"] is JsonValue paid && paid.TryGetValue<decimal>(out var value) ? value : (decimal?)null;
            invoices.Add(new GhostInvoice(date.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture), date, amount, url));
        }
        return invoices;
    }

    public static string? ParseUserId(JsonNode response) =>
        response["user"]?["id"] is JsonValue id ? id.ToString() : null;

    /// <summary>Stripe's PDF lookup for a hosted invoice page, or null for a link that is not one.</summary>
    public static Uri? PdfFileUrl(string hostedUrl)
    {
        if (!Uri.TryCreate(hostedUrl, UriKind.Absolute, out var url) || url.Host != "invoice.stripe.com")
            return null;
        var parts = url.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts is not ["i", var account, var secret])
            return null;
        return new Uri($"https://invoicedata.stripe.com/invoice_pdf_file_url/{Uri.EscapeDataString(account)}?secret={Uri.EscapeDataString(secret)}");
    }

    /// <summary>The file name of a <c>Content-Disposition</c> header (<c>Invoice-A8C7D18-0118.pdf</c>).</summary>
    public static string? FileNameFrom(string? contentDisposition)
    {
        if (contentDisposition is null || FileNamePattern().Match(contentDisposition) is not { Success: true } match)
            return null;
        var name = Path.GetFileName(match.Groups["name"].Value.Trim());
        return name.Length > 0 && name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ? name : null;
    }

    [GeneratedRegex("""filename="?(?<name>[^";]+)"?""", RegexOptions.IgnoreCase)]
    private static partial Regex FileNamePattern();

    public sealed record GhostError(string? Type, string Message, string? Context);

    /// <summary>The first error of a Ghost Admin API answer (<c>{"errors":[{"type":…,"message":…,"context":…}]}</c>).</summary>
    public static GhostError? ParseError(string body)
    {
        try
        {
            var error = JsonNode.Parse(body)?["errors"]?[0];
            return error?["message"]?.GetValue<string>() is { } message
                ? new GhostError(error["type"]?.GetValue<string>(), message, error["context"]?.GetValue<string>())
                : null;
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    // ---- APIs ------------------------------------------------------------------------------------------------------

    /// <summary>The site's Ghost Admin API with the session cookie. Ghost checks the Origin of session requests.</summary>
    private sealed class AdminApi(IAPIRequestContext request, Uri site)
    {
        private readonly string origin = site.GetLeftPart(UriPartial.Authority);

        public async Task<bool> IsSignedInAsync()
        {
            var response = await request.GetAsync(Url("users/me/"), new() { Headers = Headers(), FailOnStatusCode = false });
            return response.Ok;
        }

        public async Task<(int Status, string Body)> SendAsync(string method, string path, object data)
        {
            var response = await request.FetchAsync(Url(path), new() { Method = method, Headers = Headers(), DataObject = data, FailOnStatusCode = false });
            return (response.Status, await response.TextAsync());
        }

        public async Task<string> BillingTokenAsync()
        {
            var response = await request.GetAsync(Url("identities/?audience=billing"), new() { Headers = Headers(), FailOnStatusCode = false });
            if (!response.Ok)
                throw new InvalidOperationException($"ghost: no billing token (HTTP {response.Status}); only the site owner can see the billing.");
            return JsonNode.Parse(await response.TextAsync())?["identities"]?[0]?["token"]?.GetValue<string>()
                   ?? throw new InvalidOperationException("ghost: the billing token is missing in the answer.");
        }

        private string Url(string path) => $"{origin}/ghost/api/admin/{path}";

        private Dictionary<string, string> Headers() => new()
        {
            ["Accept"] = "application/json",
            ["Origin"] = origin,
            ["Referer"] = origin + "/ghost/",
        };
    }

    /// <summary>The billing app's backend: POST with the JWT in the body.</summary>
    private sealed class BillingApi(IAPIRequestContext request, string jwt)
    {
        public async Task<JsonNode> PostAsync(string call, object body)
        {
            var payload = JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(body))!.AsObject();
            payload["jwt"] = jwt;
            var response = await request.PostAsync($"{BillingOrigin}/api/{call}", new()
            {
                Headers = new Dictionary<string, string>
                {
                    ["Accept"] = "application/json",
                    ["Content-Type"] = "application/json",
                    ["Origin"] = BillingOrigin,
                    ["Referer"] = BillingOrigin + "/",
                },
                Data = payload.ToJsonString(),
                FailOnStatusCode = false,
            });
            if (!response.Ok)
                throw new InvalidOperationException($"ghost: billing call {call} answered HTTP {response.Status}.");
            return JsonNode.Parse(await response.TextAsync()) ?? throw new InvalidOperationException($"ghost: empty answer to {call}.");
        }
    }
}
