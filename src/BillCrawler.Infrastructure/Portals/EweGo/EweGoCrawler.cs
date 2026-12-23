using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using BillCrawler.Core.Shared.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;

namespace BillCrawler.Infrastructure.Portals.EweGo;

/// <summary>
/// EWE Go (charging tariff). The mails from <c>noreply@ewe-go.de</c> ("Ihre EWE Go Ladetarif-Rechnung "Juni, 2026"")
/// carry neither PDF nor link; the invoice is in the customer portal <c>portal.ewe-go.de</c>. The portal is a single
/// page app on AWS Cognito (form login, no second factor) that reads a GraphQL API on <c>api-portal.ewe-go.de/v1</c>
/// with a Bearer token: <c>contract.invoices</c> lists the invoices of a billing contract, <c>invoiceDocument</c> gives
/// a presigned S3 link to the PDF that lives for an hour.
/// </summary>
/// <remarks>
/// The crawler logs in with the browser, takes the Bearer token and customer id from the portal's own API calls and then
/// calls the API itself. The API has no invoice date (the PDF's "Rechnungsdatum" is the day the mail is sent, a few
/// days after the month), so each PDF is filed under the stored mail whose subject names the billing month.
/// </remarks>
public sealed class EweGoCrawler(IDocumentStore store, ILogger<EweGoCrawler> logger) : IPortalCrawler
{
    private const string ApiUrl = "https://api-portal.ewe-go.de/v1";
    private const string ApiHost = "api-portal.ewe-go.de";
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    public string Name => "ewe-go";
    public string VendorDomain => "ewe-go.de";
    public Uri StartUrl { get; } = new("https://portal.ewe-go.de/");

    public async IAsyncEnumerable<PortalDownload> DownloadInvoicesAsync(IPage page, PortalCredentials credentials, DateTimeOffset since,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var session = new ApiSession();
        page.Request += session.Observe;
        try
        {
            await EnsureLoggedInAsync(page, credentials, ct);
            await session.WaitAsync(ct);
        }
        finally
        {
            page.Request -= session.Observe;
        }

        var api = new Api(page.Context.APIRequest, session.Authorization!);
        var contracts = ParseBillingContracts(await api.QueryAsync(ContractsQuery, new { customerId = session.CustomerId }));
        var stored = await store.ListAsync(since.AddMonths(-1), null, ct).ToListAsync(ct);
        var storedOrigins = stored.Select(d => d.Origin).OfType<string>().ToHashSet(StringComparer.Ordinal);

        foreach (var contract in contracts)
        {
            var invoices = new List<EweGoInvoice>();
            string? after = null;
            do
            {
                var result = await api.QueryAsync(InvoicesQuery, new
                {
                    contractId = contract, after, first = 50,
                    startDate = since.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    endDate = DateTimeOffset.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                });
                var (items, next) = ParseInvoices(result);
                invoices.AddRange(items);
                after = next;
            } while (after is not null);
            logger.LogInformation("ewe-go: {Count} invoice(s) in contract {Contract}", invoices.Count, contract);

            // The API's date filter does not go by billing period (it returns invoices from years before), so filter
            // here: an invoice counts as issued up to a week after its period ends.
            foreach (var invoice in invoices.Where(i => i.Date is not { } d || d + NotificationMailMatcher.After >= since))
            {
                ct.ThrowIfCancellationRequested();
                // Stored before, under its mail or on its own: its mail holds a portal file now, so FindMail would no
                // longer pick it and the runner's date window may miss it.
                if (storedOrigins.Contains($"portal:{Name}:{invoice.Id}"))
                    continue;
                var details = await api.QueryAsync(DocumentQuery, new { documentId = invoice.DocumentId });
                if (details["data"]?["invoiceDocument"]?["url"]?.GetValue<string>() is not { } url)
                {
                    logger.LogWarning("ewe-go: invoice {Invoice} has no document link", invoice.Id);
                    continue;
                }
                var response = await page.Context.APIRequest.GetAsync(url, new() { FailOnStatusCode = false });
                var body = await response.BodyAsync();
                if (!response.Ok || !body.AsSpan().StartsWith("%PDF"u8))
                {
                    logger.LogWarning("ewe-go: invoice {Invoice} gave HTTP {Status}, no PDF", invoice.Id, response.Status);
                    continue;
                }
                yield return new PortalDownload(invoice.Id, invoice.Date, invoice.FileName, body, FindMail(stored, invoice));
            }
        }
    }

    public async Task EnsureLoggedInAsync(IPage page, PortalCredentials credentials, CancellationToken ct)
    {
        if (!Uri.TryCreate(page.Url, UriKind.Absolute, out var current) || current.Host != StartUrl.Host)
            await page.GotoAsync(StartUrl.ToString());
        await page.WaitForLoadStateAsync(LoadState.NetworkIdle);

        var reject = page.GetByText("Ablehnen", new() { Exact = true });
        if (await reject.IsVisibleAsync())
            await reject.ClickAsync();
        if (!IsLoginPage(page.Url))
            return;

        logger.LogInformation("ewe-go: logging in");
        await page.FillAsync("#email", credentials.Username);
        await page.FillAsync("input[type=password]", credentials.Password);
        await page.ClickAsync("button[type=submit]");
        try
        {
            await page.WaitForURLAsync(url => !IsLoginPage(url), new() { Timeout = 30_000 });
        }
        catch (TimeoutException)
        {
            var error = await page.Locator("[role=alert], .MuiAlert-message, .Mui-error").AllInnerTextsAsync();
            var text = string.Join(" ", error.Select(t => t.Trim()).Where(t => t.Length > 0));
            throw new InvalidOperationException($"ewe-go: login did not finish: {(text.Length > 0 ? text : "still on the login page")}");
        }
        await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
    }

    private static bool IsLoginPage(string url) => new Uri(url).AbsolutePath.StartsWith("/login", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The stored EWE Go mail for this invoice: its subject names the billing month (<c>"Juni, 2026"</c>) and it holds no
    /// file from this portal yet. Null when there is none (then the runner matches by date).
    /// </summary>
    public static SourceInfo? FindMail(IEnumerable<CollectedDocument> documents, EweGoInvoice invoice)
    {
        if (invoice.Month is not { } month)
            return null;
        var label = $"\"{MonthLabel(month)}\"";
        return documents
            .Where(d => d.Source.SourceType == "mail" && NotificationMailMatcher.IsFromDomain(d.Source.Sender, "ewe-go.de"))
            .GroupBy(d => SourceInfo.GroupIdOf(d.Source))
            .Where(g => !g.Any(d => d.Origin?.StartsWith("portal:ewe-go:", StringComparison.Ordinal) == true))
            .Select(g => g.First().Source)
            .Where(s => s.Subject?.Contains(label, StringComparison.OrdinalIgnoreCase) == true)
            .OrderBy(s => s.ReceivedAt)
            .FirstOrDefault();
    }

    /// <summary>"Juni, 2026", as in the subject of the invoice mail.</summary>
    public static string MonthLabel(DateOnly month) => $"{German.DateTimeFormat.GetMonthName(month.Month)}, {month.Year}";

    // ---- API ------------------------------------------------------------------------------------------------------

    /// <summary>A PDF in the invoice list: a monthly charging invoice or the invoice for an RFID card.</summary>
    /// <param name="Month">First day of the billing period; null for an RFID card.</param>
    public sealed record EweGoInvoice(string Id, string DocumentId, DateOnly? Month, DateTimeOffset? Date, string FileName);

    public static IReadOnlyList<string> ParseBillingContracts(JsonNode response) =>
        response["data"]?["customer"]?["contracts"]?.AsArray()
            .Where(c => c?["isBillingContract"]?.GetValue<bool>() == true)
            .Select(c => c!["id"]!.GetValue<string>())
            .ToList() ?? [];

    /// <returns>The invoices with a PDF, and the cursor of the next page (null on the last one).</returns>
    public static (IReadOnlyList<EweGoInvoice> Invoices, string? Next) ParseInvoices(JsonNode response)
    {
        var connection = response["data"]?["contract"]?["invoices"];
        var invoices = new List<EweGoInvoice>();
        foreach (var node in connection?["edges"]?.AsArray().Select(e => e?["node"]) ?? [])
        {
            if (node?["id"]?.GetValue<string>() is not { } id)
                continue;
            var documents = node["documents"];
            if (documents?["invoicePdf"]?["id"]?.GetValue<string>() is { } chargePdf)
            {
                var start = DateOf(node["billingPeriodStart"]);
                var end = DateOf(node["billingPeriodEnd"]);
                var month = start is { } s ? new DateOnly(s.Year, s.Month, 1) : (DateOnly?)null;
                invoices.Add(new EweGoInvoice(id, chargePdf, month, Midnight(end ?? start),
                    month is { } m ? $"EWE-Go_Rechnung_{m:yyyy-MM}.pdf" : $"EWE-Go_Rechnung_{id}.pdf"));
            }
            else if (documents?["rfidCardInvoicePdf"]?["id"]?.GetValue<string>() is { } cardPdf)
            {
                invoices.Add(new EweGoInvoice(id, cardPdf, null, Midnight(DateOf(node["shippingDate"])), $"EWE-Go_Ladekarte_{id}.pdf"));
            }
        }
        var pageInfo = connection?["pageInfo"];
        var next = pageInfo?["hasNextPage"]?.GetValue<bool>() == true ? pageInfo["endCursor"]?.GetValue<string>() : null;
        return (invoices, next);
    }

    private static DateOnly? DateOf(JsonNode? value) =>
        value?.GetValue<string>() is { Length: >= 10 } text
        && DateOnly.TryParseExact(text[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : null;

    private static DateTimeOffset? Midnight(DateOnly? date) =>
        date is { } d ? new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero) : null;

    /// <summary>Picks the Bearer token and the customer id from the portal's own GraphQL calls.</summary>
    private sealed class ApiSession
    {
        private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string? Authorization { get; private set; }
        public string? CustomerId { get; private set; }

        public void Observe(object? sender, IRequest request)
        {
            if (request.Method != "POST" || !Uri.TryCreate(request.Url, UriKind.Absolute, out var url) || url.Host != ApiHost)
                return;
            if (request.Headers.TryGetValue("authorization", out var auth) && auth.StartsWith("Bearer ", StringComparison.Ordinal))
                Authorization = auth;
            try
            {
                if (request.PostData is { } body && JsonNode.Parse(body)?["variables"]?["customerId"]?.GetValue<string>() is { } id)
                    CustomerId = id;
            }
            catch (JsonException)
            {
            }
            if (Authorization is not null && CustomerId is not null)
                ready.TrySetResult();
        }

        public async Task WaitAsync(CancellationToken ct)
        {
            try
            {
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
            }
            catch (TimeoutException)
            {
                throw new InvalidOperationException("ewe-go: the portal made no API call with a customer id after login.");
            }
        }
    }

    private sealed class Api(IAPIRequestContext request, string authorization)
    {
        public async Task<JsonNode> QueryAsync(string query, object variables)
        {
            var response = await request.PostAsync(ApiUrl, new()
            {
                Headers = new Dictionary<string, string>
                {
                    ["Authorization"] = authorization,
                    ["client-type"] = "CSS",
                    ["Origin"] = "https://portal.ewe-go.de",
                    ["Referer"] = "https://portal.ewe-go.de/",
                },
                DataObject = new { query, variables },
                FailOnStatusCode = false,
            });
            if (response.Status is 401 or 403)
                throw new InvalidOperationException($"ewe-go: the API refused the session (HTTP {response.Status}).");
            if (!response.Ok)
                throw new InvalidOperationException($"ewe-go: the API answered HTTP {response.Status}.");
            var json = JsonNode.Parse(await response.TextAsync()) ?? throw new InvalidOperationException("ewe-go: empty API answer.");
            if (json["errors"] is JsonArray { Count: > 0 } errors)
                throw new InvalidOperationException($"ewe-go: API error: {errors[0]?["message"]}");
            return json;
        }
    }

    private const string ContractsQuery = """
        query GetCustomerContracts($customerId: String!) {
          customer(customerId: $customerId) { contracts { id isBillingContract } }
        }
        """;

    private const string InvoicesQuery = """
        query getContractInvoicesPaginated($contractId: String!, $after: String, $first: Int = 20, $startDate: String!, $endDate: String!) {
          contract(contractId: $contractId) {
            invoices(after: $after, first: $first, startDate: $startDate, endDate: $endDate) {
              edges { node {
                ... on ChargeInvoice { id billingPeriodStart billingPeriodEnd documents { invoicePdf { id name } } }
                ... on RfidCardInvoice { id shippingDate documents { rfidCardInvoicePdf { id name } } }
              } }
              pageInfo { hasNextPage endCursor }
            }
          }
        }
        """;

    private const string DocumentQuery = """
        query GetDocumentDetails($documentId: String!) { invoiceDocument(documentId: $documentId) { url expirationDate } }
        """;
}
