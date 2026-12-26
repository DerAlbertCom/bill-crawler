using BillCrawler.Core.Shared.Pdf;
using BillCrawler.Infrastructure.Portals;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;

namespace BillCrawler.Infrastructure.Pdf;

/// <summary>
/// Prints HTML to A4 with Chromium. Mails are untrusted: scripts are off and the page may load nothing but images,
/// styles and fonts from the web, and those only when images are wanted.
/// </summary>
public sealed class PlaywrightHtmlPdfPrinter(ILogger<PlaywrightHtmlPdfPrinter> logger) : IHtmlPdfPrinter
{
    private const float LoadTimeoutMs = 20_000;
    /// <summary>A4 less 10 mm margins, in CSS pixels.</summary>
    private const int PrintWidth = 718;

    public async Task<IHtmlPdfSession> StartAsync(bool loadImages, CancellationToken ct)
    {
        var playwright = await Playwright.CreateAsync();
        try
        {
            var browser = await PlaywrightPortalRunner.LaunchAsync(playwright, headless: true, logger);
            var context = await browser.NewContextAsync(new()
            {
                JavaScriptEnabled = false,
                Locale = "de-DE",
                UserAgent = PlaywrightPortalRunner.UserAgent(browser.Version),
                ViewportSize = new() { Width = PrintWidth, Height = 1000 },
            });
            await context.RouteAsync("**/*", route =>
                loadImages && IsAllowed(route.Request.Url, route.Request.ResourceType) ? route.ContinueAsync() : route.AbortAsync());
            return new Session(playwright, browser, context, logger);
        }
        catch
        {
            playwright.Dispose();
            throw;
        }
    }

    public static bool IsAllowed(string url, string resourceType) =>
        resourceType is "image" or "stylesheet" or "font"
        && Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);

    private sealed class Session(IPlaywright playwright, IBrowser browser, IBrowserContext context, ILogger logger) : IHtmlPdfSession
    {
        public async Task<byte[]> PrintAsync(string html, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var page = await context.NewPageAsync();
            try
            {
                try
                {
                    await page.SetContentAsync(html, new() { WaitUntil = WaitUntilState.Load, Timeout = LoadTimeoutMs });
                }
                catch (TimeoutException)
                {
                    logger.LogWarning("Some images did not load in time; printing without them");
                }

                // A mail wider than the page would be cut off at the right.
                var width = await page.EvaluateAsync<int>("() => document.documentElement.scrollWidth");
                return await page.PdfAsync(new()
                {
                    Format = "A4",
                    PrintBackground = true,
                    Scale = Math.Clamp((float)PrintWidth / Math.Max(width, 1), 0.3f, 1f),
                    Margin = new() { Top = "10mm", Bottom = "10mm", Left = "10mm", Right = "10mm" },
                });
            }
            finally
            {
                await page.CloseAsync();
            }
        }

        public async ValueTask DisposeAsync()
        {
            await browser.DisposeAsync();
            playwright.Dispose();
        }
    }
}
