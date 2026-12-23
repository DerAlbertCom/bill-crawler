using BillCrawler.Core.Features.Mail;
using Microsoft.Extensions.Logging;

namespace BillCrawler.Infrastructure.Portals;

/// <summary>
/// Reads a one-time code that a portal mails during login (e.g. Ghost's "770718 is your Ghost sign in verification
/// code") from the connected mailbox, so the login needs nobody at hand. Without a mailbox sign-in, or when no such mail
/// arrives in time, it gives up and the crawler asks a person instead.
/// </summary>
public sealed class MailedCodeReader(IMailboxClient mailbox, ILogger<MailedCodeReader> logger)
{
    /// <summary>Mail servers and this machine may disagree on the time a little.</summary>
    private static readonly TimeSpan ClockSkew = TimeSpan.FromMinutes(1);

    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Waits for the newest mail received after <paramref name="requestedAt"/> from which <paramref name="codeFrom"/>
    /// reads a code.
    /// </summary>
    /// <param name="requestedAt">When the login asked the portal to send the code.</param>
    /// <returns>The code, or null when none arrived within <paramref name="timeout"/> or the mailbox cannot be read.</returns>
    public async Task<string?> WaitForCodeAsync(Func<MailSummary, string?> codeFrom, DateTimeOffset requestedAt, TimeSpan timeout, CancellationToken ct)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        var since = requestedAt - ClockSkew;
        while (true)
        {
            string? code = null;
            try
            {
                // Oldest first: the last match is the newest code.
                await foreach (var mail in mailbox.ListMessagesAsync(since, ct))
                {
                    if (!mail.SentByMailbox && mail.ReceivedAt >= since && codeFrom(mail) is { } found)
                        code = found;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning("Cannot read the mailbox for the sign-in code: {Message}", ex.Message);
                return null;
            }

            if (code is not null)
                return code;
            if (DateTimeOffset.UtcNow + PollInterval > deadline)
                return null;
            await Task.Delay(PollInterval, ct);
        }
    }
}
