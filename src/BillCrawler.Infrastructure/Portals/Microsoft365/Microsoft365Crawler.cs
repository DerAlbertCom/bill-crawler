using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using BillCrawler.Core.Shared.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;

namespace BillCrawler.Infrastructure.Portals.Microsoft365;

/// <summary>
/// Microsoft 365 invoices of the accounts under the Microsoft Customer Agreement, from the admin center (Billing, "Bills &amp;
/// payments"). Microsoft does not mail all of them. Accounts under the older Online Services agreement get their
/// invoices by mail with the PDF attached and are not read here.
/// </summary>
/// <remarks>
/// The billing page reads Azure's billing API (<c>management.azure.com/providers/Microsoft.Billing</c>); the crawler takes the
/// bearer token from the page's own calls. <c>billingAccounts</c> lists the accounts, <c>{account}/invoices</c> their
/// invoices, <c>{invoice}/download</c> starts making a PDF whose link <c>operationResults</c> gives a few seconds later.
/// <para>When Microsoft corrects an invoice it sets it to "Void" and issues a credit note and a new invoice, which names
/// both (<c>rebillDetails</c>). All three are downloaded, since the first amount was charged.</para>
/// </remarks>
public sealed class Microsoft365Crawler(IDocumentStore store, ISecondFactorPrompt secondFactor, ILogger<Microsoft365Crawler> logger) : IPortalCrawler
{
    private const string Api = "https://management.azure.com";
    private const string AccountsVersion = "2022-10-01-privatepreview", InvoicesVersion = "2020-11-01-privatepreview";

    /// <summary>The mail sender of Microsoft's e-invoices (XML), which name the invoice as payment reference.</summary>
    private const string EInvoiceDomain = "pageroonline.com";
    private static readonly TimeSpan PageTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan PdfTimeout = TimeSpan.FromSeconds(90);

    public string Name => "microsoft365";
    public string VendorDomain => "microsoft.com";
    public Uri StartUrl { get; } = new("https://admin.microsoft.com/Adminportal/Home#/billoverview");

    // Microsoft's mails are about several accounts and mostly not about one invoice.
    public bool FilesUnderVendorMails => false;

    public Task EnsureLoggedInAsync(IPage page, PortalCredentials credentials, CancellationToken ct) => OpenBillingAsync(page, credentials, ct);

    public async IAsyncEnumerable<PortalDownload> DownloadInvoicesAsync(IPage page, PortalCredentials credentials, DateTimeOffset since,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var token = await OpenBillingAsync(page, credentials, ct);

        var accounts = ParseAccounts(await GetAsync(page, token,
            $"{Api}/providers/Microsoft.Billing/billingAccounts?api-version={AccountsVersion}"));
        if (accounts.Count == 0)
            throw new InvalidOperationException("microsoft365: no billing account under the Microsoft Customer Agreement found.");

        foreach (var account in accounts)
        {
            // The period can lie before the invoice date.
            var from = Uri.EscapeDataString((since - TimeSpan.FromDays(62)).UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
            var to = Uri.EscapeDataString(DateTime.UtcNow.AddDays(1).ToString("O", CultureInfo.InvariantCulture));
            var invoices = new List<Invoice>();
            string? url = $"{Api}{account}/invoices?api-version={InvoicesVersion}&includeVoid=true&periodStartDate={from}&periodEndDate={to}";
            while (url is not null)
            {
                ct.ThrowIfCancellationRequested();
                var answer = await GetAsync(page, token, url);
                invoices.AddRange((answer["value"] as JsonArray ?? []).Select(ParseInvoice).OfType<Invoice>());
                url = answer["nextLink"]?.GetValue<string>() is { Length: > 0 } next && next.StartsWith(Api + "/", StringComparison.Ordinal) ? next : null;
            }

            // Credit notes are not in the list; the new invoice names them.
            foreach (var id in invoices.Where(i => i.Date >= since).Select(i => i.CreditNoteId).OfType<string>()
                         .Where(id => invoices.All(i => !i.Id.Equals(id, StringComparison.OrdinalIgnoreCase))).Distinct().ToList())
            {
                if (ParseInvoice(await GetAsync(page, token, $"{Api}{id}?api-version={InvoicesVersion}")) is { } note)
                    invoices.Add(note);
            }

            var wanted = invoices.Where(i => i.Date >= since).ToList();
            logger.LogInformation("microsoft365: {Count} invoice(s) since {Since:d} in {Account}", wanted.Count, since, account.Split('/')[^1]);
            foreach (var invoice in wanted)
            {
                ct.ThrowIfCancellationRequested();
                if (await IsStoredAsync(invoice, ct)) // Microsoft takes about ten seconds to make each PDF
                    continue;
                if (await DownloadAsync(page, token, invoice, ct) is not { } pdf)
                    continue;
                yield return new PortalDownload(invoice.Number, invoice.Date, invoice.FileName, pdf, await FindEInvoiceMailAsync(invoice, ct));
            }
        }
    }

    private async Task<byte[]?> DownloadAsync(IPage page, string token, Invoice invoice, CancellationToken ct)
    {
        var request = page.Context.APIRequest;
        var headers = new Dictionary<string, string> { ["authorization"] = token };
        var response = await request.PostAsync(
            $"{Api}{invoice.Id}/download?api-version={InvoicesVersion}&documentName={Uri.EscapeDataString(invoice.Document)}",
            new() { Headers = headers, FailOnStatusCode = false });

        var deadline = DateTimeOffset.UtcNow + PdfTimeout;
        while (response.Status == 202 && DateTimeOffset.UtcNow < deadline
               && response.Headers.TryGetValue("location", out var location) && location.StartsWith(Api + "/", StringComparison.Ordinal))
        {
            var seconds = response.Headers.TryGetValue("retry-after", out var after) && int.TryParse(after, out var s) ? Math.Clamp(s, 1, 30) : 5;
            await Task.Delay(TimeSpan.FromSeconds(seconds), ct);
            var next = await request.GetAsync(location, new() { Headers = headers, FailOnStatusCode = false });
            // A later 202 need not repeat the location.
            if (next.Status == 202 && !next.Headers.ContainsKey("location"))
                continue;
            response = next;
        }

        if (response.Status == 200 && PdfLink(await response.TextAsync()) is { } link)
        {
            var pdf = await request.GetAsync(link.ToString(), new() { FailOnStatusCode = false }); // a signed link: without the token
            var body = await pdf.BodyAsync();
            if (body.AsSpan().StartsWith("%PDF"u8))
                return body;
            logger.LogWarning("microsoft365: the file of {Invoice} gave HTTP {Status}, no PDF", invoice.Number, pdf.Status);
            return null;
        }
        logger.LogWarning("microsoft365: the download of {Invoice} gave HTTP {Status}, no link", invoice.Number, response.Status);
        return null;
    }

    private async Task<bool> IsStoredAsync(Invoice invoice, CancellationToken ct) =>
        await store.ListAsync(invoice.Date.AddDays(-2), invoice.Date.AddDays(14), ct).AnyAsync(
            d => d.Origin == $"portal:{Name}:{invoice.Number}" || (d.Source.SourceType == $"portal:{Name}" && d.Source.SourceId == invoice.Number), ct);

    /// <summary>The stored mail with the e-invoice (XML) of the same invoice, so that both are one entry.</summary>
    private async Task<SourceInfo?> FindEInvoiceMailAsync(Invoice invoice, CancellationToken ct)
    {
        await foreach (var document in store.ListAsync(invoice.Date.AddDays(-2), invoice.Date.AddDays(14), ct))
        {
            if (document.Kind == DocumentKind.EInvoiceXml && NotificationMailMatcher.IsFromDomain(document.Source.Sender, EInvoiceDomain)
                && (await File.ReadAllTextAsync(document.FilePath, ct)).Contains($">{invoice.Number}<", StringComparison.Ordinal))
                return document.Source;
        }
        return null;
    }

    /// <summary>Opens the billing page, logging in if asked to, and returns the authorization header of its API calls.</summary>
    private async Task<string> OpenBillingAsync(IPage page, PortalCredentials credentials, CancellationToken ct)
    {
        string? token = null;
        void Listen(object? sender, IRequest request)
        {
            if (request.Url.StartsWith(Api + "/providers/Microsoft.Billing/", StringComparison.OrdinalIgnoreCase)
                && request.Headers.TryGetValue("authorization", out var value) && value.StartsWith("Bearer ", StringComparison.Ordinal))
                token = value;
        }

        page.Request += Listen;
        try
        {
            await page.GotoAsync(StartUrl.ToString(), new() { WaitUntil = WaitUntilState.DOMContentLoaded });
            var deadline = DateTimeOffset.UtcNow + PageTimeout;
            while (token is null)
            {
                ct.ThrowIfCancellationRequested();
                if (new Uri(page.Url).Host == MicrosoftLogin.Host)
                {
                    await new MicrosoftLogin(Name, secondFactor, logger).RunAsync(page, credentials, ct);
                    deadline = DateTimeOffset.UtcNow + PageTimeout; // the person's time does not count
                }
                if (DateTimeOffset.UtcNow > deadline)
                    throw new InvalidOperationException($"microsoft365: the billing page did not load its data (at {new Uri(page.Url).Host}); does the account have a billing role?");
                await page.WaitForTimeoutAsync(500);
            }
            return token;
        }
        finally
        {
            page.Request -= Listen;
        }
    }

    private static async Task<JsonNode> GetAsync(IPage page, string token, string url)
    {
        var response = await page.Context.APIRequest.GetAsync(url,
            new() { Headers = new Dictionary<string, string> { ["authorization"] = token }, FailOnStatusCode = false });
        if (!response.Ok || JsonNode.Parse(await response.TextAsync()) is not { } json)
            throw new InvalidOperationException($"microsoft365: {new Uri(url).AbsolutePath.Split('/')[^1]} answered HTTP {response.Status}.");
        return json;
    }

    // ---- API ------------------------------------------------------------------------------------------------------

    /// <param name="Id">Resource path, <c>/providers/Microsoft.Billing/billingAccounts/…/invoices/G…</c>.</param>
    /// <param name="Document">Name of the PDF to ask for.</param>
    /// <param name="CreditNoteId">Resource path of the credit note for the invoice this one replaces.</param>
    public sealed record Invoice(string Id, string Number, DateTimeOffset Date, string Document, bool Void = false, bool CreditNote = false, string? CreditNoteId = null)
    {
        public string FileName => $"Microsoft_{Number}{(CreditNote ? "_CreditNote" : Void ? "_Void" : "")}.pdf";
    }

    /// <summary>Resource paths of the active accounts under the Microsoft Customer Agreement.</summary>
    public static IReadOnlyList<string> ParseAccounts(JsonNode response) =>
        (response["value"] as JsonArray ?? [])
            .Where(a => a?["properties"]?["agreementType"]?.GetValue<string>() == "MicrosoftCustomerAgreement"
                        && a["properties"]?["accountStatus"]?.GetValue<string>() == "Active")
            .Select(a => ResourcePath(a?["id"]))
            .OfType<string>()
            .Distinct()
            .ToList();

    /// <summary>One invoice; null without a date or a document.</summary>
    public static Invoice? ParseInvoice(JsonNode? item)
    {
        var properties = item?["properties"];
        var documents = properties?["documents"] as JsonArray ?? [];
        if (ResourcePath(item?["id"]) is not { } id
            || item?["name"]?.GetValue<string>() is not { Length: > 0 } number
            || !DateTimeOffset.TryParse(properties?["invoiceDate"]?.GetValue<string>(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date)
            || documents.Select(d => d?["name"]?.GetValue<string>()).FirstOrDefault(n => !string.IsNullOrEmpty(n)) is not { } document)
            return null;
        return new Invoice(id, number, date, document,
            Void: properties?["status"]?.GetValue<string>() == "Void",
            CreditNote: properties?["documentType"]?.GetValue<string>() == "CreditNote",
            CreditNoteId: ResourcePath(properties?["rebillDetails"]?["creditNoteDocumentId"]));
    }

    /// <summary>The link in the answer to a finished download.</summary>
    public static Uri? PdfLink(string json)
    {
        try
        {
            var answer = JsonNode.Parse(json);
            var url = (answer?["url"] ?? answer?["properties"]?["url"])?.GetValue<string>();
            return Uri.TryCreate(url, UriKind.Absolute, out var link) && link.Scheme == Uri.UriSchemeHttps ? link : null;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private static string? ResourcePath(JsonNode? id) =>
        id?.GetValue<string>() is { } path && path.StartsWith("/providers/Microsoft.Billing/billingAccounts/", StringComparison.OrdinalIgnoreCase) ? path : null;
}
