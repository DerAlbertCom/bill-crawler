using BillCrawler.Core.Shared.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;

namespace BillCrawler.Infrastructure.Portals;

public sealed record PortalCredentials(string Username, string Password);

/// <summary>A file a portal crawler downloaded.</summary>
public sealed record PortalDownload(string InvoiceId, DateTimeOffset? InvoiceDate, string FileName, byte[] Content);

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

    IAsyncEnumerable<PortalDownload> DownloadInvoicesAsync(IPage page, PortalCredentials credentials, DateTimeOffset since, CancellationToken ct);
}

/// <summary>Runs portal crawlers in a Playwright Chromium and hands their downloads to the document store.</summary>
public sealed class PlaywrightPortalRunner(IEnumerable<IPortalCrawler> crawlers, IDocumentStore store, IConfiguration configuration, ILogger<PlaywrightPortalRunner> logger)
{
    public IReadOnlyList<string> Portals => crawlers.Select(c => c.Name).Order().ToList();

    public async Task<int> RunAsync(string name, DateTimeOffset since, bool headless, CancellationToken ct)
    {
        var crawler = crawlers.FirstOrDefault(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                      ?? throw new KeyNotFoundException($"Unknown portal '{name}'. Known: {string.Join(", ", Portals)}");
        var section = configuration.GetSection($"Portals:{crawler.Name}");
        var credentials = new PortalCredentials(
            section["Username"] ?? throw new InvalidOperationException($"Portals:{crawler.Name}:Username is not set."),
            section["Password"] ?? throw new InvalidOperationException($"Portals:{crawler.Name}:Password is not set."));

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = headless });
        await using var context = await browser.NewContextAsync(new BrowserNewContextOptions { AcceptDownloads = true, Locale = "de-DE" });
        var page = await context.NewPageAsync();

        var saved = 0;
        await foreach (var download in crawler.DownloadInvoicesAsync(page, credentials, since, ct))
        {
            var source = new SourceInfo($"portal:{crawler.Name}", download.InvoiceId, $"portal@{crawler.VendorDomain}", download.FileName, download.InvoiceDate);
            if (store.Exists(source))
                continue;
            await store.SaveAsync(source, [new IncomingFile(download.FileName, "application/pdf", download.Content)], ct);
            saved++;
            logger.LogInformation("{Portal}: stored {File}", crawler.Name, download.FileName);
        }
        return saved;
    }
}
