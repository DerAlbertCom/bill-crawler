using BillCrawler.Core.Shared.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Playwright;

namespace BillCrawler.Infrastructure.Portals;

public sealed record PortalCredentials(string Username, string Password)
{
    /// <summary>True when nobody sees the browser, so a login step only a person can do (a captcha) cannot happen.</summary>
    public bool Headless { get; init; }
}

/// <summary>A file a portal crawler downloaded.</summary>
/// <param name="Mail">The stored mail the invoice belongs to, when the crawler knows it (e.g. it followed that mail's
/// link). Otherwise the runner looks for the announcing mail by vendor domain and date.</param>
public sealed record PortalDownload(string InvoiceId, DateTimeOffset? InvoiceDate, string FileName, byte[] Content, SourceInfo? Mail = null);

/// <summary>
/// One web portal (e.g. a telecom or utility customer area). Each implementation logs in, opens the invoice list
/// and downloads invoices not seen before. Implementations are added per vendor as the project grows.
/// </summary>
public interface IPortalCrawler
{
    /// <summary>Short name used in config (<c>Portals:{Name}</c>) and on the command line.</summary>
    string Name { get; }

    /// <summary>Mail domain of the vendor, stored as sender so mail and portal invoices share templates.</summary>
    string VendorDomain { get; }

    /// <summary>The page with the invoice list; <c>portals record</c> opens it.</summary>
    Uri StartUrl { get; }

    /// <summary>False for a portal whose invoices open without an account (links in the vendor's mails).</summary>
    bool NeedsLogin => true;

    /// <summary>
    /// False when the vendor's mails never announce single invoices (e.g. Tesla: subscription confirmations, export
    /// mails): a download without <see cref="PortalDownload.Mail"/> is then always stored as its own portal item instead
    /// of being filed under a mail of the vendor near its date.
    /// </summary>
    bool FilesUnderVendorMails => true;

    /// <summary>The id of the invoice a mail body links to; null when it links none or the portal has no such links.</summary>
    string? LinkedInvoiceId(string mailHtml) => null;

    /// <summary>
    /// For a portal without login: downloads the invoices linked in these stored mails (all from <see cref="VendorDomain"/>).
    /// The mail fetch calls it for the mails it has just stored.
    /// </summary>
    IAsyncEnumerable<PortalDownload> DownloadForMailsAsync(IPage page, IReadOnlyList<SourceInfo> mails, CancellationToken ct) =>
        throw new NotSupportedException($"{Name} cannot download for single mails.");

    /// <summary>Opens <see cref="StartUrl"/> and logs in if the portal asks for it.</summary>
    Task EnsureLoggedInAsync(IPage page, PortalCredentials credentials, CancellationToken ct);

    IAsyncEnumerable<PortalDownload> DownloadInvoicesAsync(IPage page, PortalCredentials credentials, DateTimeOffset since, CancellationToken ct);
}

/// <summary>
/// Runs portal crawlers in a Playwright Chromium and hands their downloads to the document store.
/// The browser session (cookies, local storage) is kept per portal in <c>{data}/auth/portal-{name}.json</c>,
/// so a login (and any second factor) is not needed on every run.
/// </summary>
public sealed class PlaywrightPortalRunner(
    IEnumerable<IPortalCrawler> crawlers,
    IDocumentStore store,
    IConfiguration configuration,
    IOptions<StorageOptions> storage,
    ILogger<PlaywrightPortalRunner> logger)
{
    public IReadOnlyList<string> Portals => crawlers.Select(c => c.Name).Order().ToList();

    public async Task<int> RunAsync(string name, DateTimeOffset since, bool headless, CancellationToken ct)
    {
        var crawler = Find(name);
        var credentials = RequiredCredentials(crawler) with { Headless = headless };

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchAsync(playwright, headless, logger);
        await using var context = await browser.NewContextAsync(ContextOptions(browser, crawler.Name));
        var page = await context.NewPageAsync();

        var saved = 0;
        try
        {
            await foreach (var download in crawler.DownloadInvoicesAsync(page, credentials, since, ct))
            {
                if (await StoreAsync(crawler, download, ct))
                    saved++;
            }
        }
        finally
        {
            await SaveSessionAsync(context, crawler.Name);
        }
        return saved;
    }

    /// <summary>
    /// Runs every portal that needs no login for those of <paramref name="mails"/> that come from its vendor, e.g. Paddle
    /// for a new "Your Sizzy invoice" mail, right after a mail fetch stored them. A failing portal is logged and skipped,
    /// so it never fails the fetch.
    /// </summary>
    /// <returns>Number of invoices stored.</returns>
    public async Task<int> RunForMailsAsync(IReadOnlyList<SourceInfo> mails, CancellationToken ct)
    {
        var work = crawlers
            .Where(c => !c.NeedsLogin)
            .Select(c => (Crawler: c, Mails: mails.Where(m => NotificationMailMatcher.IsFromDomain(m.Sender, c.VendorDomain)).ToList()))
            .Where(w => w.Mails.Count > 0)
            .ToList();
        if (work.Count == 0)
            return 0;

        var saved = 0;
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchAsync(playwright, headless: true, logger);
        foreach (var (crawler, vendorMails) in work)
        {
            try
            {
                await using var context = await browser.NewContextAsync(ContextOptions(browser, crawler.Name));
                var page = await context.NewPageAsync();
                await foreach (var download in crawler.DownloadForMailsAsync(page, vendorMails, ct))
                {
                    if (await StoreAsync(crawler, download, ct))
                        saved++;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "{Portal}: fetching the invoices of {Count} new mail(s) failed", crawler.Name, vendorMails.Count);
            }
        }
        return saved;
    }

    /// <summary>Logs in (asking for a second factor if the portal wants one) and keeps the session, without downloading.</summary>
    public async Task LoginAsync(string name, bool headless, CancellationToken ct)
    {
        var crawler = Find(name);
        if (!crawler.NeedsLogin)
            return;
        var credentials = RequiredCredentials(crawler) with { Headless = headless };

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchAsync(playwright, headless, logger);
        await using var context = await browser.NewContextAsync(ContextOptions(browser, crawler.Name));
        var page = await context.NewPageAsync();
        await crawler.EnsureLoggedInAsync(page, credentials, ct);
        await SaveSessionAsync(context, crawler.Name);
    }

    /// <summary>When the portal's browser session was last saved; null when there is none.</summary>
    public DateTimeOffset? SessionSavedAt(string name) =>
        File.Exists(SessionPath(name)) ? File.GetLastWriteTimeUtc(SessionPath(name)) : null;

    /// <summary>
    /// The vendor's mails among <paramref name="documents"/> whose invoice a run of the portal can still add, oldest
    /// first. None for a portal that never files under mails; a second mail about an invoice that is already stored
    /// (EasyPark sends some receipts twice) does not count either.
    /// </summary>
    public async Task<IReadOnlyList<SourceInfo>> MailsWaitingForInvoiceAsync(string name, IReadOnlyList<CollectedDocument> documents, CancellationToken ct)
    {
        var crawler = Find(name);
        if (!crawler.FilesUnderVendorMails)
            return [];

        var origins = documents.Select(d => d.Origin).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var waiting = new List<SourceInfo>();
        foreach (var mail in NotificationMailMatcher.MailsWithoutInvoiceFile(documents, crawler.VendorDomain))
        {
            var body = documents.FirstOrDefault(d => d.Kind == DocumentKind.MailBody && SourceInfo.GroupIdOf(d.Source) == SourceInfo.GroupIdOf(mail));
            var invoiceId = body is not null && File.Exists(body.FilePath)
                ? crawler.LinkedInvoiceId(await File.ReadAllTextAsync(body.FilePath, ct))
                : null;
            if (invoiceId is null || !origins.Contains($"portal:{crawler.Name}:{invoiceId}"))
                waiting.Add(mail);
        }
        return waiting;
    }

    /// <summary>True when credentials for the portal are configured.</summary>
    public bool HasCredentials(string name) => CredentialsFor(name) is not null;

    /// <summary>False when the portal's invoices open without logging in.</summary>
    public bool NeedsLogin(string name) => Find(name).NeedsLogin;

    /// <summary>
    /// Files a download under the mail that announced it (one entry per invoice), or as its own portal item when no
    /// such mail is stored. False when it was stored before, in either place.
    /// </summary>
    private async Task<bool> StoreAsync(IPortalCrawler crawler, PortalDownload download, CancellationToken ct)
    {
        var source = new SourceInfo($"portal:{crawler.Name}", download.InvoiceId, $"portal@{crawler.VendorDomain}", download.FileName, download.InvoiceDate);
        if (store.Exists(source))
            return false;

        var originPrefix = $"portal:{crawler.Name}:";
        var origin = originPrefix + download.InvoiceId;
        var file = new IncomingFile(download.FileName, "application/pdf", download.Content, origin);

        if (download.Mail is { } known && store.Exists(known))
        {
            var received = known.ReceivedAt ?? download.InvoiceDate ?? DateTimeOffset.UtcNow;
            var files = await store.ListAsync(received.AddDays(-1), received.AddDays(1), ct).ToListAsync(ct);
            if (files.Any(d => d.Origin == origin))
                return false;
            await store.AddFilesAsync(known, [file], ct);
            logger.LogInformation("{Portal}: added {File} to the mail \"{Subject}\" of {Received:d}", crawler.Name, download.FileName, known.Subject, known.ReceivedAt);
            return true;
        }

        if (crawler.FilesUnderVendorMails && download.InvoiceDate is { } date)
        {
            var nearby = await store.ListAsync(date - NotificationMailMatcher.Before, date + NotificationMailMatcher.After + TimeSpan.FromDays(1), ct).ToListAsync(ct);
            if (nearby.Any(d => d.Origin == origin))
                return false;
            if (NotificationMailMatcher.Find(nearby, crawler.VendorDomain, date, originPrefix) is { } mail)
            {
                await store.AddFilesAsync(mail, [file], ct);
                logger.LogInformation("{Portal}: added {File} to the mail \"{Subject}\" of {Received:d}", crawler.Name, download.FileName, mail.Subject, mail.ReceivedAt);
                return true;
            }
        }

        await store.SaveAsync(source, [file with { Origin = null }], ct);
        logger.LogInformation("{Portal}: stored {File} (no matching mail)", crawler.Name, download.FileName);
        return true;
    }

    /// <summary>
    /// Opens a visible browser on the portal (or <paramref name="url"/>) and records all traffic to a HAR file until the
    /// window is closed. The user logs in and clicks through the invoice list; the HAR shows which requests a crawler
    /// has to make. The session is kept, so a following <see cref="RunAsync"/> starts logged in.
    /// </summary>
    /// <returns>Path of the HAR file. It holds session cookies and personal data: keep it local.</returns>
    public async Task<string> RecordAsync(string name, Uri? url, CancellationToken ct)
    {
        var crawler = crawlers.FirstOrDefault(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        var portalName = crawler?.Name ?? name;
        var start = url ?? crawler?.StartUrl
                    ?? throw new KeyNotFoundException($"Unknown portal '{name}'. Pass --url or use one of: {string.Join(", ", Portals)}");

        var folder = Path.Combine(storage.Value.ResolvedDataDirectory, "portals", "recordings");
        Directory.CreateDirectory(folder);
        var harPath = Path.Combine(folder, $"{SafeName(portalName)}-{DateTimeOffset.Now:yyyyMMdd-HHmmss}.har");

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchAsync(playwright, headless: false, logger);
        var options = ContextOptions(browser, portalName);
        // The page follows the window size; the default fixed 1280x720 viewport cuts off pages in a resized or tiled window
        options.ViewportSize = ViewportSize.NoViewport;
        options.RecordHarPath = harPath;
        options.RecordHarContent = HarContentPolicy.Embed;
        var context = await browser.NewContextAsync(options);
        var page = await context.NewPageAsync();

        var closed = new TaskCompletionSource();
        page.Close += (_, _) => closed.TrySetResult();
        browser.Disconnected += (_, _) => closed.TrySetResult();
        await using (ct.Register(() => closed.TrySetResult()))
        {
            await page.GotoAsync(start.ToString());
            if (crawler is not null && url is null && CredentialsFor(crawler.Name) is { } credentials)
            {
                try
                {
                    await crawler.EnsureLoggedInAsync(page, credentials, ct);
                    Console.WriteLine("Logged in.");
                }
                catch (Exception ex) when (ex is PlaywrightException or TimeoutException or InvalidOperationException)
                {
                    Console.Error.WriteLine($"Automatic login failed, log in by hand: {ex.Message}");
                }
            }
            else
                Console.WriteLine($"No credentials in Portals:{portalName}: log in by hand.");
            await closed.Task;
        }

        if (browser.IsConnected)
        {
            await SaveSessionAsync(context, portalName);
            await context.CloseAsync(); // writes the HAR
        }
        return harPath;
    }

    /// <summary>Launches Chromium; installs it first if this Playwright version's browser is missing.</summary>
    internal static async Task<IBrowser> LaunchAsync(IPlaywright playwright, bool headless, ILogger logger)
    {
        var options = new BrowserTypeLaunchOptions
        {
            Headless = headless,
            // The full Chromium in its new headless mode instead of the separate headless shell, which bot checks
            // (Akamai on tesla.com) turn away with "Access Denied".
            Channel = "chromium",
            // Without the automation marks (navigator.webdriver, the "controlled by automated software" bar): with them
            // bot checks such as Tesla's login captcha reject every answer.
            IgnoreDefaultArgs = ["--enable-automation"],
            Args = ["--disable-blink-features=AutomationControlled"],
        };
        try
        {
            return await playwright.Chromium.LaunchAsync(options);
        }
        catch (PlaywrightException ex) when (ex.Message.Contains("Executable doesn't exist", StringComparison.Ordinal))
        {
            logger.LogWarning("Chromium for this Playwright version is missing; installing it");
            Console.Error.WriteLine("Installing Chromium for Playwright (one time)...");
            var exitCode = await Task.Run(() => Microsoft.Playwright.Program.Main(["install", "chromium"]));
            if (exitCode != 0)
                throw new InvalidOperationException($"Installing Chromium failed (exit code {exitCode}). Run `playwright.ps1 install chromium` by hand.");
            return await playwright.Chromium.LaunchAsync(options);
        }
    }

    private PortalCredentials RequiredCredentials(IPortalCrawler crawler) =>
        CredentialsFor(crawler.Name)
        ?? (crawler.NeedsLogin
            ? throw new InvalidOperationException($"Portals:{crawler.Name}:Username and :Password must be set.")
            : new PortalCredentials("", ""));

    private PortalCredentials? CredentialsFor(string portal)
    {
        var section = configuration.GetSection($"Portals:{portal}");
        return section["Username"] is { Length: > 0 } user && section["Password"] is { Length: > 0 } password
            ? new PortalCredentials(user, password)
            : null;
    }

    private IPortalCrawler Find(string name) =>
        crawlers.FirstOrDefault(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
        ?? throw new KeyNotFoundException($"Unknown portal '{name}'. Known: {string.Join(", ", Portals)}");

    private BrowserNewContextOptions ContextOptions(IBrowser browser, string portal)
    {
        var options = new BrowserNewContextOptions
        {
            AcceptDownloads = true, Locale = "de-DE", TimezoneId = "Europe/Berlin", UserAgent = UserAgent(browser.Version),
        };
        if (File.Exists(SessionPath(portal)))
            options.StorageStatePath = SessionPath(portal);
        return options;
    }

    /// <summary>
    /// The user agent of a desktop Chrome of this version. Headless Chromium says "HeadlessChrome", which bot checks
    /// refuse; the visible one gets the same string, so a session from a login by hand still fits.
    /// </summary>
    public static string UserAgent(string browserVersion)
    {
        var major = browserVersion.Split('.')[0];
        var platform = OperatingSystem.IsWindows() ? "Windows NT 10.0; Win64; x64"
            : OperatingSystem.IsMacOS() ? "Macintosh; Intel Mac OS X 10_15_7"
            : "X11; Linux x86_64";
        return $"Mozilla/5.0 ({platform}) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/{major}.0.0.0 Safari/537.36";
    }

    private async Task SaveSessionAsync(IBrowserContext context, string portal)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SessionPath(portal))!);
            await context.StorageStateAsync(new BrowserContextStorageStateOptions { Path = SessionPath(portal) });
        }
        catch (PlaywrightException ex)
        {
            logger.LogWarning(ex, "{Portal}: could not save the browser session", portal);
        }
    }

    private string SessionPath(string portal) =>
        Path.Combine(storage.Value.ResolvedDataDirectory, "auth", $"portal-{SafeName(portal)}.json");

    private static string SafeName(string name) =>
        string.Concat(name.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) || c == '-' ? c : '_'));
}
