using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using BillCrawler.Core.Shared.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;

namespace BillCrawler.Infrastructure.Portals.YouTube;

/// <summary>
/// YouTube Premium (and Premium Lite) invoices from the activity list of Google Payments
/// (<c>pay.google.com/gp/w/home/activity</c>). Other Google purchases in the list are left alone.
/// </summary>
/// <remarks>
/// The list is a widget in an iframe from <c>payments.google.com/…/timelineview</c>. Each of its calls carries a state token
/// from the answer before, so the crawler clicks the rows and reads the widget's answers
/// (<c>timelineview/submit</c>) instead of making the calls itself. The answer for a row holds the date, the
/// transaction id and the link of "Download tax invoice".
/// <para>The login is <see cref="GoogleLogin"/>; Google's session cookies are valid for over a year.</para>
/// </remarks>
public sealed partial class YouTubeCrawler(ISecondFactorPrompt secondFactor, ILogger<YouTubeCrawler> logger) : IPortalCrawler
{
    private const string PaymentsBase = "https://payments.google.com";
    private const string RowSelector = "tr.b3id-widget-table-data-row[data-row-type='1']";
    private const int MaxPages = 100;
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    public string Name => "youtube";
    public string VendorDomain => "youtube.com";

    // hl=en: the crawler reads labels and dates, which follow the account's language otherwise.
    public Uri StartUrl { get; } = new("https://pay.google.com/gp/w/home/activity?hl=en");

    public async Task EnsureLoggedInAsync(IPage page, PortalCredentials credentials, CancellationToken ct)
    {
        await page.GotoAsync(StartUrl.ToString(), new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
        if (new Uri(page.Url).Host != StartUrl.Host)
            await new GoogleLogin(Name, secondFactor, logger).RunAsync(page, credentials, StartUrl.Host, ct);
    }

    public async IAsyncEnumerable<PortalDownload> DownloadInvoicesAsync(IPage page, PortalCredentials credentials, DateTimeOffset since,
        [EnumeratorCancellation] CancellationToken ct)
    {
        await EnsureLoggedInAsync(page, credentials, ct);
        var frame = await FindTimelineAsync(page, ct);
        var rows = await LoadRowsAsync(page, frame, since, ct);

        var today = DateOnly.FromDateTime(DateTime.Today);
        var wanted = rows
            .Select((text, index) => (Index: index, Text: text, Date: RowDate(text, today)))
            .Where(r => IsPremium(r.Text) && (r.Date is not { } date || AtBerlin(date) >= since))
            .ToList();
        logger.LogInformation("youtube: {Count} Premium payment(s) since {Since:d}, {Total} transactions listed", wanted.Count, since, rows.Count);

        foreach (var row in wanted)
        {
            ct.ThrowIfCancellationRequested();
            var answer = await SubmitAsync(page, () => frame.Locator(RowSelector).Nth(row.Index).ClickAsync());
            var payment = ParsePayment(answer);
            await CloseDetailsAsync(frame);

            if (payment is not { TransactionId: { } id, InvoicePath: { } path })
            {
                logger.LogWarning("youtube: no invoice for \"{Row}\" (status {Status})", row.Text, payment.Status);
                continue;
            }

            var response = await page.Context.APIRequest.GetAsync(PaymentsBase + path, new() { FailOnStatusCode = false });
            var body = await response.BodyAsync();
            if (!body.AsSpan().StartsWith("%PDF"u8))
            {
                logger.LogWarning("youtube: invoice of {Transaction} gave HTTP {Status}, no PDF", id, response.Status);
                continue;
            }
            var date = payment.Date ?? row.Date;
            var fileName = FileNameFrom(response.Headers.GetValueOrDefault("content-disposition")) ?? $"{id}.pdf";
            yield return new PortalDownload(id, date is { } d ? AtBerlin(d) : null, $"YouTube_{fileName}", body);
        }
    }

    // ---- Widget ---------------------------------------------------------------------------------------------------

    /// <summary>Waits for the iframe with the transaction list.</summary>
    private static async Task<IFrame> FindTimelineAsync(IPage page, CancellationToken ct)
    {
        for (var i = 0; i < 60; i++)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var frame in page.Frames.Where(f => f.Url.Contains("/timelineview", StringComparison.Ordinal)))
            {
                if (await frame.Locator(RowSelector).CountAsync() > 0)
                    return frame;
            }
            await page.WaitForTimeoutAsync(500);
        }
        throw new InvalidOperationException("youtube: the transaction list of Google Payments did not appear (page changed, or no transactions).");
    }

    /// <summary>The text of each row, after "View more transactions" has loaded rows back to <paramref name="since"/>.</summary>
    private static async Task<IReadOnlyList<string>> LoadRowsAsync(IPage page, IFrame frame, DateTimeOffset since, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var locator = frame.Locator(RowSelector);
        var more = frame.GetByRole(AriaRole.Button, new() { Name = "View more transactions" });
        var rows = await locator.AllInnerTextsAsync();
        for (var i = 0; i < MaxPages; i++)
        {
            ct.ThrowIfCancellationRequested();
            var oldest = rows.Select(r => RowDate(r, today)).LastOrDefault(d => d is not null);
            if ((oldest is { } date && AtBerlin(date) < since) || await more.CountAsync() == 0 || !await more.First.IsVisibleAsync())
                return rows;

            var before = rows.Count;
            await SubmitAsync(page, () => more.First.ClickAsync());
            for (var wait = 0; wait < 20 && await locator.CountAsync() == before; wait++)
                await page.WaitForTimeoutAsync(250);
            rows = await locator.AllInnerTextsAsync();
            if (rows.Count <= before)
                return rows;
        }
        return rows;
    }

    /// <summary>Does <paramref name="action"/> and returns the widget's answer to it.</summary>
    private static async Task<string> SubmitAsync(IPage page, Func<Task> action)
    {
        var response = await page.RunAndWaitForResponseAsync(action, r => r.Url.Contains("/timelineview/submit", StringComparison.Ordinal));
        if (!response.Ok)
            throw new InvalidOperationException($"youtube: the transaction list answered HTTP {response.Status}.");
        return await response.TextAsync();
    }

    private static async Task CloseDetailsAsync(IFrame frame)
    {
        var close = frame.Locator(".b3id-section-close:visible").First;
        await close.ClickAsync();
        await close.WaitForAsync(new() { State = WaitForSelectorState.Hidden });
    }

    // ---- Parsing --------------------------------------------------------------------------------------------------

    public sealed record Payment(string? TransactionId, DateOnly? Date, string? Status, string? InvoicePath);

    /// <summary>True for a row like "YouTube / Dec 3 · Premium Lite / -€7.99"; false for other Google purchases.</summary>
    public static bool IsPremium(string rowText) =>
        rowText.Contains("YouTube", StringComparison.OrdinalIgnoreCase) && rowText.Contains("Premium", StringComparison.OrdinalIgnoreCase);

    /// <summary>The date of a row: "Dec 3, 2025 · …", or "Dec 3 · …" for the current year.</summary>
    public static DateOnly? RowDate(string rowText, DateOnly today)
    {
        var match = RowDatePattern().Match(rowText);
        if (!match.Success)
            return null;
        var hasYear = match.Groups["y"].Success;
        var year = hasYear ? match.Groups["y"].Value : today.Year.ToString(CultureInfo.InvariantCulture);
        if (!DateOnly.TryParseExact($"{match.Groups["m"].Value} {match.Groups["d"].Value} {year}", "MMM d yyyy",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return null;
        // One day of slack: the list may use another time zone.
        return !hasYear && date > today.AddDays(1) ? date.AddYears(-1) : date;
    }

    /// <summary>
    /// Reads the answer for a clicked row: JSON arrays without names behind a <c>)]}'</c> line, so values are found by the
    /// label before them or by their shape.
    /// </summary>
    public static Payment ParsePayment(string answer)
    {
        var start = answer.IndexOf('{');
        if (start < 0)
            return new Payment(null, null, null, null);
        using var json = JsonDocument.Parse(answer.AsMemory(start));
        var texts = Strings(json.RootElement).ToList();

        DateOnly? date = null;
        foreach (var text in texts)
        {
            if (DateOnly.TryParseExact(text, "dddd, MMMM d, yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            {
                date = parsed;
                break;
            }
        }
        return new Payment(After("Transaction id"), date, After("Status"),
            texts.FirstOrDefault(t => t.StartsWith("/payments/apis-secure/doc/", StringComparison.Ordinal)));

        string? After(string label)
        {
            var index = texts.IndexOf(label);
            return index >= 0 && index + 1 < texts.Count ? texts[index + 1] : null;
        }
    }

    private static IEnumerable<string> Strings(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => [element.GetString()!],
        JsonValueKind.Array => element.EnumerateArray().SelectMany(Strings),
        JsonValueKind.Object => element.EnumerateObject().SelectMany(p => Strings(p.Value)),
        _ => [],
    };

    /// <summary>"5439-45.pdf" from <c>attachment;filename="5439-45.pdf";filename*=UTF-8''5439-45.pdf</c>.</summary>
    public static string? FileNameFrom(string? disposition)
    {
        var match = FileNamePattern().Match(disposition ?? "");
        return match.Success && Path.GetFileName(match.Groups["name"].Value.Trim()) is { Length: > 0 } name ? name : null;
    }

    /// <summary>Noon, so the day stays the same in UTC, which the store files by.</summary>
    private static DateTimeOffset AtBerlin(DateOnly date)
    {
        var noon = date.ToDateTime(new TimeOnly(12, 0));
        return new DateTimeOffset(noon, Berlin.GetUtcOffset(noon));
    }

    [GeneratedRegex(@"\b(?<m>Jan|Feb|Mar|Apr|May|Jun|Jul|Aug|Sep|Oct|Nov|Dec)[a-z]*\s+(?<d>\d{1,2})(?:,\s*(?<y>\d{4}))?\s*·")]
    private static partial Regex RowDatePattern();

    [GeneratedRegex("""filename="?(?<name>[^";]+)"?""", RegexOptions.IgnoreCase)]
    private static partial Regex FileNamePattern();
}
