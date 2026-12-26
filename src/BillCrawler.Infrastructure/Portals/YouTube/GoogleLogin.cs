using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;

namespace BillCrawler.Infrastructure.Portals.YouTube;

/// <summary>
/// The Google login at <c>accounts.google.com</c>: e-mail, password, then the code of an authenticator app, which
/// <see cref="ISecondFactorPrompt"/> asks for (console or web UI). Google may start the second step with a passkey or a
/// phone prompt; the login then goes through "Try another way" to the authenticator app.
/// </summary>
public sealed partial class GoogleLogin(string portal, ISecondFactorPrompt secondFactor, ILogger logger)
{
    private const string AuthHost = "accounts.google.com";
    private const string AuthenticatorOption = "[data-challengetype='6']";
    private const int MaxCodeAttempts = 3;
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(30);

    public enum Step { Email, Password, Code, ChooseMethod, OtherMethod, ChooseAccount, Speedbump, Rejected, Unknown }

    /// <summary>Which login page this is, by its path (<c>/v3/signin/challenge/pwd</c>, …).</summary>
    public static Step StepOf(Uri url)
    {
        var path = url.AbsolutePath;
        if (url.Host != AuthHost) return Step.Unknown;
        if (path.Contains("rejected", StringComparison.OrdinalIgnoreCase)) return Step.Rejected;
        if (path.Contains("/speedbump", StringComparison.Ordinal)) return Step.Speedbump;
        if (path.Contains("/accountchooser", StringComparison.Ordinal)) return Step.ChooseAccount;
        if (path.EndsWith("/identifier", StringComparison.Ordinal) || path.EndsWith("/confirmidentifier", StringComparison.Ordinal)) return Step.Email;
        if (path.EndsWith("/challenge/pwd", StringComparison.Ordinal)) return Step.Password;
        if (path.EndsWith("/challenge/totp", StringComparison.Ordinal)) return Step.Code;
        if (path.EndsWith("/challenge/selection", StringComparison.Ordinal)) return Step.ChooseMethod;
        return path.Contains("/challenge/", StringComparison.Ordinal) ? Step.OtherMethod : Step.Unknown;
    }

    /// <summary>Goes through the login pages until the browser is back on <paramref name="targetHost"/>.</summary>
    public async Task RunAsync(IPage page, PortalCredentials credentials, string targetHost, CancellationToken ct)
    {
        logger.LogInformation("{Portal}: logging in to Google", portal);
        var codeAttempts = 0;
        var lastPath = "";
        var deadline = DateTimeOffset.UtcNow + StepTimeout;
        while (new Uri(page.Url) is var url && url.Host != targetHost)
        {
            ct.ThrowIfCancellationRequested();
            if (url.AbsolutePath != lastPath)
            {
                lastPath = url.AbsolutePath;
                deadline = DateTimeOffset.UtcNow + StepTimeout;
            }
            if (DateTimeOffset.UtcNow > deadline)
                throw Failed($"stuck at {url.Host}{url.AbsolutePath}{await ErrorTextAsync(page)}");

            switch (StepOf(url))
            {
                case Step.Rejected:
                    throw Failed("Google refused this browser as not secure");
                case Step.ChooseAccount:
                    await ClickIfVisibleAsync(page.Locator($"[data-identifier='{credentials.Username.Replace("'", "\\'")}' i]"));
                    break;
                case Step.Email:
                    if (await page.Locator("#ca").IsVisibleAsync())
                        throw Failed("Google asks for a captcha. Log in once with `portals record " + portal + "`");
                    if (await IsVisibleAsync(page.Locator("#identifierId")))
                        await SubmitAsync(page, page.Locator("#identifierId"), credentials.Username, "e-mail address");
                    else
                        await ClickIfVisibleAsync(page.Locator("#identifierNext button"));
                    break;
                case Step.Password:
                    if (await IsVisibleAsync(page.Locator("input[name=Passwd]")))
                        await SubmitAsync(page, page.Locator("input[name=Passwd]"), credentials.Password, "password");
                    break;
                case Step.ChooseMethod:
                    await ClickIfVisibleAsync(page.Locator(AuthenticatorOption));
                    break;
                case Step.OtherMethod:
                    await ClickIfVisibleAsync(page.GetByRole(AriaRole.Button, new() { NameRegex = AnotherWay() }));
                    break;
                case Step.Speedbump: // "Add a passkey?" and the like
                    await ClickIfVisibleAsync(page.GetByRole(AriaRole.Button, new() { NameRegex = NotNow() }));
                    break;
                case Step.Code:
                    var input = page.Locator("input[name=totpPin]");
                    if (!await IsVisibleAsync(input))
                        break;
                    var answer = await secondFactor.AskForCodeAsync(portal, "Google: code from the authenticator app", ct);
                    codeAttempts++;
                    try
                    {
                        await SubmitAsync(page, input, new string(answer.Where(char.IsAsciiDigit).ToArray()), "code");
                    }
                    catch (InvalidOperationException ex) when (codeAttempts < MaxCodeAttempts)
                    {
                        logger.LogWarning("{Error}; asking again", ex.Message);
                    }
                    deadline = DateTimeOffset.UtcNow + StepTimeout; // the person's time does not count
                    break;
            }
            await page.WaitForTimeoutAsync(500);
        }
    }

    /// <summary>Submits one field and waits for the next page; throws when Google marks the value as wrong or nothing happens.</summary>
    private async Task SubmitAsync(IPage page, ILocator input, string value, string what)
    {
        var path = new Uri(page.Url).AbsolutePath;
        await input.First.FillAsync(value);
        await input.First.PressAsync("Enter");
        var deadline = DateTimeOffset.UtcNow + StepTimeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            await page.WaitForTimeoutAsync(500);
            if (new Uri(page.Url).AbsolutePath != path)
                return;
            if (await page.Locator("input[aria-invalid=true]").CountAsync() > 0)
                break;
        }
        if (await page.Locator("#ca").IsVisibleAsync())
            throw Failed("Google asks for a captcha. Log in once with `portals record " + portal + "`");
        throw Failed($"the {what} was not accepted{await ErrorTextAsync(page)}");
    }

    private static async Task<bool> IsVisibleAsync(ILocator locator) =>
        await locator.CountAsync() > 0 && await locator.First.IsVisibleAsync();

    private static async Task ClickIfVisibleAsync(ILocator locator)
    {
        if (await IsVisibleAsync(locator))
            await locator.First.ClickAsync();
    }

    private static async Task<string> ErrorTextAsync(IPage page)
    {
        var texts = await page.Locator("[aria-live=assertive]:visible, [role=alert]:visible").AllInnerTextsAsync();
        var text = string.Join(" ", texts.Select(t => t.Trim()).Where(t => t.Length > 0).Distinct());
        return text.Length > 0 ? $": {text}" : "";
    }

    private InvalidOperationException Failed(string reason) => new($"{portal}: Google login failed: {reason}.");

    [GeneratedRegex("Try another way|Andere Option|Andere Methode|Weitere Optionen", RegexOptions.IgnoreCase)]
    private static partial Regex AnotherWay();

    [GeneratedRegex("Not now|Nicht jetzt|Jetzt nicht|Später", RegexOptions.IgnoreCase)]
    private static partial Regex NotNow();
}
