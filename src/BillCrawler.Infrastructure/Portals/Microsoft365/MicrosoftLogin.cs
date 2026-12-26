using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;

namespace BillCrawler.Infrastructure.Portals.Microsoft365;

/// <summary>
/// The Microsoft login for work accounts at <c>login.microsoftonline.com</c>: e-mail, password, then the Authenticator
/// app. Microsoft shows a number the person has to type into the app; <see cref="ISecondFactorPrompt"/> passes it on
/// (console or web UI) and the login waits for the approval. When Microsoft offers no such request, the login asks for
/// the app's one-time code instead.
/// </summary>
public sealed partial class MicrosoftLogin(string portal, ISecondFactorPrompt secondFactor, ILogger logger)
{
    public const string Host = "login.microsoftonline.com";
    private const int MaxCodeAttempts = 3;
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Microsoft drops an unanswered request after about a minute.</summary>
    private static readonly TimeSpan ApprovalTimeout = TimeSpan.FromSeconds(90);

    // The pages share one URL, so the visible elements tell them apart.
    private const string Email = "#i0116", Password = "#i0118:not(.moveOffScreen)", Next = "#idSIButton9";
    private const string Code = "input[name=otc]", CodeSubmit = "#idSubmit_SAOTCC_Continue";
    private const string CodeOption = "[data-value='PhoneAppOTP']", ApprovalOption = "[data-value='PhoneAppNotification']", AnotherWay = "#signInAnotherWay", StaySignedIn = "#KmsiDescription";
    private const string ApprovalNumber = "#idRichContext_DisplaySign";
    private const string Errors = "#usernameError, #passwordError, #i0116Error, #i0118Error, #idSpan_SAOTCC_Error_OTC, #idDiv_SAASDS_Description, #service_exception_message";

    /// <summary>Goes through the login pages until the browser has left the login host.</summary>
    public async Task RunAsync(IPage page, PortalCredentials credentials, CancellationToken ct)
    {
        logger.LogInformation("{Portal}: logging in to Microsoft", portal);
        var codeAttempts = 0;
        var listSeen = false; // the list of ways to sign in; it is where the approval can be chosen
        var deadline = DateTimeOffset.UtcNow + StepTimeout;
        while (new Uri(page.Url).Host == Host)
        {
            ct.ThrowIfCancellationRequested();
            if (DateTimeOffset.UtcNow > deadline)
                throw Failed($"stuck at \"{await PageTextAsync(page)}\"");

            var moved = true;
            if (await VisibleAsync(page, ApprovalNumber))
                await WaitForApprovalAsync(page, ct);
            else if (await VisibleAsync(page, ApprovalOption))
            {
                listSeen = true;
                await TryClickAsync(page.Locator(ApprovalOption));
            }
            else if (!listSeen && await VisibleAsync(page, Code) && await VisibleAsync(page, AnotherWay))
            {
                listSeen = true; // Microsoft starts with the code when it was used last
                await TryClickAsync(page.Locator(AnotherWay));
            }
            else if (await VisibleAsync(page, Code))
            {
                var answer = await secondFactor.AskForCodeAsync(portal, "Microsoft: code from the authenticator app", ct);
                codeAttempts++;
                await page.Locator(Code).First.FillAsync(new string(answer.Where(char.IsAsciiDigit).ToArray()));
                await page.Locator(CodeSubmit).ClickAsync(new() { Timeout = 10_000 });
                if (!await GoneAsync(page, Code, ct))
                {
                    if (codeAttempts >= MaxCodeAttempts)
                        throw Failed($"the code was not accepted{await ErrorTextAsync(page)}");
                    logger.LogWarning("{Portal}: the code was not accepted; asking again", portal);
                }
            }
            else if (await VisibleAsync(page, CodeOption))
            {
                listSeen = true;
                await TryClickAsync(page.Locator(CodeOption));
            }
            else if (await VisibleAsync(page, AnotherWay))
            {
                await page.WaitForTimeoutAsync(1500); // the number may come a moment after the link
                if (await VisibleAsync(page, ApprovalNumber))
                    continue;
                await TryClickAsync(page.Locator(AnotherWay));
            }
            else if (await VisibleAsync(page, StaySignedIn))
                await TryClickAsync(page.Locator(Next));
            else if (await VisibleAsync(page, Password))
                await SubmitAsync(page, Password, credentials.Password, "password", ct);
            else if (await VisibleAsync(page, Email))
                await SubmitAsync(page, Email, credentials.Username, "e-mail address", ct);
            else if (await page.GetByText(NotNow()).CountAsync() > 0) // "Let's protect your account": offers another sign-in method
                await TryClickAsync(page.GetByText(NotNow()));
            else
                moved = false;

            if (moved)
                deadline = DateTimeOffset.UtcNow + StepTimeout; // also: the person's time does not count
            await page.WaitForTimeoutAsync(700);
        }
    }

    private async Task WaitForApprovalAsync(IPage page, CancellationToken ct)
    {
        var number = (await page.Locator(ApprovalNumber).First.InnerTextAsync()).Trim();
        await secondFactor.ShowAsync(portal, $"Enter {number} in the Microsoft Authenticator app to approve the login.", ct);
        try
        {
            var deadline = DateTimeOffset.UtcNow + ApprovalTimeout;
            while (new Uri(page.Url).Host == Host && await VisibleAsync(page, ApprovalNumber))
            {
                if (DateTimeOffset.UtcNow > deadline)
                    throw Failed("the request in the Authenticator app was not approved in time");
                await Task.Delay(500, ct);
            }
        }
        finally
        {
            await secondFactor.ShowAsync(portal, null, CancellationToken.None);
        }
    }

    private async Task SubmitAsync(IPage page, string field, string value, string what, CancellationToken ct)
    {
        await page.Locator(field).FillAsync(value, new() { Timeout = 10_000 });
        await page.Locator(Next).ClickAsync(new() { Timeout = 10_000 });
        if (!await GoneAsync(page, field, ct))
            throw Failed($"the {what} was not accepted{await ErrorTextAsync(page)}");
    }

    /// <summary>Waits for a field to disappear; false when Microsoft shows an error or nothing happens.</summary>
    private static async Task<bool> GoneAsync(IPage page, string field, CancellationToken ct)
    {
        var deadline = DateTimeOffset.UtcNow + StepTimeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            await page.WaitForTimeoutAsync(500);
            if (new Uri(page.Url).Host != Host || !await VisibleAsync(page, field))
                return true;
            if (await ErrorTextAsync(page) is { Length: > 0 })
                return false;
        }
        return false;
    }

    /// <summary>Clicks, unless the page is just changing; the caller then looks at the new page.</summary>
    private static async Task TryClickAsync(ILocator element)
    {
        try
        {
            await element.First.ClickAsync(new() { Timeout = 3_000 });
            await element.Page.WaitForTimeoutAsync(1500); // a second click would send a second request to the app
        }
        catch (Exception ex) when (ex is TimeoutException or PlaywrightException)
        {
        }
    }

    private static async Task<bool> VisibleAsync(IPage page, string selector)
    {
        try
        {
            return await page.Locator(selector).First.IsVisibleAsync();
        }
        catch (PlaywrightException)
        {
            return false; // the page is just changing
        }
    }

    private static async Task<string> ErrorTextAsync(IPage page)
    {
        try
        {
            var texts = await page.Locator(Errors).AllInnerTextsAsync();
            var text = string.Join(" ", texts.Select(t => t.Trim()).Where(t => t.Length > 0));
            return text.Length > 0 ? $": {text}" : "";
        }
        catch (PlaywrightException)
        {
            return "";
        }
    }

    private static async Task<string> PageTextAsync(IPage page)
    {
        var text = await page.Locator("body").InnerTextAsync();
        text = string.Join(" / ", text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return text.Length > 300 ? text[..300] + "…" : text;
    }

    [GeneratedRegex(@"^\s*(Nicht jetzt|Not now|Skip for now)\b", RegexOptions.IgnoreCase)]
    private static partial Regex NotNow();

    private InvalidOperationException Failed(string reason) => new($"{portal}: Microsoft login failed: {reason}.");
}
