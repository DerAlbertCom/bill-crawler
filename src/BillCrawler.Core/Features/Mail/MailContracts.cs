namespace BillCrawler.Core.Features.Mail;

/// <summary>Business settings for finding invoice mails. Connection settings live in Infrastructure.</summary>
public sealed class MailFetchOptions
{
    public const string SectionName = "Mail";

    /// <summary>Words in subject, preview or attachment name that make a mail an invoice candidate.</summary>
    public List<string> Keywords { get; set; } =
        ["rechnung", "invoice", "beleg", "receipt", "quittung", "gutschrift", "abrechnung", "faktura", "xrechnung", "zugferd"];

    /// <summary>How far back a fetch looks when no start date is given.</summary>
    public int DefaultLookbackDays { get; set; } = 90;
}

/// <param name="SentByMailbox">Written by the mailbox owner (sent or draft): an outgoing invoice, not one to collect.</param>
public sealed record MailSummary(
    string Id,
    string? InternetMessageId,
    string? Sender,
    string? Subject,
    string? Preview,
    DateTimeOffset? ReceivedAt,
    bool HasAttachments,
    bool SentByMailbox = false);

public sealed record MailAttachmentInfo(string Id, string Name, string ContentType, long Size, bool IsInline);

/// <summary>Port: read access to one mailbox (Office 365 via Microsoft Graph in Infrastructure).</summary>
public interface IMailboxClient
{
    /// <summary>Newest first, from all folders; <see cref="MailSummary.SentByMailbox"/> marks the mailbox's own mails.</summary>
    IAsyncEnumerable<MailSummary> ListMessagesAsync(DateTimeOffset since, CancellationToken ct = default);

    /// <summary>File attachments without their content.</summary>
    Task<IReadOnlyList<MailAttachmentInfo>> ListAttachmentsAsync(string messageId, CancellationToken ct = default);

    Task<byte[]> DownloadAttachmentAsync(string messageId, string attachmentId, CancellationToken ct = default);

    /// <summary>The body as HTML (plain-text bodies come back as they are).</summary>
    Task<string?> GetBodyAsync(string messageId, CancellationToken ct = default);
}

/// <summary>Port: interactive sign-in to the mailbox.</summary>
public interface IMailboxLogin
{
    /// <summary>Signs in, showing the user what to do through <paramref name="showMessage"/>. Returns the account name.</summary>
    Task<string> LoginAsync(Func<string, Task> showMessage, CancellationToken ct = default);
}

public sealed class MailNotSignedInException()
    : Exception("Not signed in to the mailbox. Run `bill-crawler mail login` first.");
