using System.Runtime.CompilerServices;
using BillCrawler.Core.Shared.Classification;
using BillCrawler.Core.Shared.Storage;

namespace BillCrawler.Core.Features.Mail;

/// <summary>Business settings for finding invoice mails. Connection settings live in Infrastructure.</summary>
public sealed class MailFetchOptions
{
    public const string SectionName = "Mail";

    /// <summary>Words in subject, preview or attachment name that make a mail an invoice candidate. They match inside
    /// words too ("Monatsrechnung"); one with a leading space only at the start of a word, so " facture" (French) does not
    /// pick up "manufacturer".</summary>
    public List<string> Keywords { get; set; } =
        ["rechnung", "invoice", "beleg", "receipt", "quittung", "gutschrift", "abrechnung", "faktura", "xrechnung", "zugferd", " facture"];

    /// <summary>
    /// Folders whose mails are not collected, as Graph well-known names: <c>deleteditems</c>, <c>junkemail</c>,
    /// <c>archive</c>, … Mails already stored stay. Sent Items and drafts are always skipped.
    /// </summary>
    public List<string> SkipFolders { get; set; } = ["deleteditems", "junkemail"];

    /// <summary>How far back the very first fetch looks. Later fetches continue where the last one stopped.</summary>
    public int DefaultLookbackDays { get; set; } = 90;
}

/// <param name="SentByMailbox">Written by the mailbox owner (sent or draft): an outgoing invoice, not one to collect.</param>
/// <param name="Folder">Display name of the folder the mail is in (in the mailbox's language).</param>
/// <param name="WellKnownFolder">Graph well-known name when the folder is a system folder (<c>deleteditems</c>, <c>junkemail</c>, …).</param>
/// <param name="Attachments">The file attachments (without content) when the listing brought them along; null: ask
/// <see cref="IMailboxClient.ListAttachmentsAsync"/>.</param>
public sealed record MailSummary(
    string Id,
    string? InternetMessageId,
    string? Sender,
    string? Subject,
    string? Preview,
    DateTimeOffset? ReceivedAt,
    bool HasAttachments,
    bool SentByMailbox = false,
    string? Folder = null,
    string? WellKnownFolder = null,
    IReadOnlyList<MailAttachmentInfo>? Attachments = null);

public sealed record MailAttachmentInfo(string Id, string Name, string ContentType, long Size, bool IsInline);

/// <summary>Port: read access to one mailbox (Office 365 via Microsoft Graph in Infrastructure).</summary>
public interface IMailboxClient
{
    /// <summary>
    /// Mails received on or after <paramref name="since"/>, oldest first, from all folders;
    /// <see cref="MailSummary.SentByMailbox"/> marks the mailbox's own mails. Oldest first lets a fetch that stops early
    /// (limit, cancel, error) be continued without a gap.
    /// </summary>
    IAsyncEnumerable<MailSummary> ListMessagesAsync(DateTimeOffset since, CancellationToken ct = default);

    /// <summary>
    /// Like <see cref="ListMessagesAsync"/>, only mails from one sender address or sender domain (subdomains included),
    /// oldest first. A mailbox that can search by sender does so; this default lists everything and filters.
    /// </summary>
    async IAsyncEnumerable<MailSummary> ListMessagesFromAsync(string senderOrDomain, DateTimeOffset since,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (var mail in ListMessagesAsync(since, ct))
        {
            if (IsFrom(mail.Sender, senderOrDomain))
                yield return mail;
        }
    }

    /// <summary>Whether <paramref name="sender"/> is the address <paramref name="senderOrDomain"/> or a sender of that domain.</summary>
    static bool IsFrom(string? sender, string senderOrDomain)
    {
        var wanted = senderOrDomain.Trim().TrimStart('@', '.');
        var source = new SourceInfo("mail", "", sender, null, null);
        return wanted.Contains('@') ? MailConditions.Matches(wanted, null, null, source) : MailConditions.Matches(null, wanted, null, source);
    }

    /// <summary>File attachments without their content.</summary>
    Task<IReadOnlyList<MailAttachmentInfo>> ListAttachmentsAsync(string messageId, CancellationToken ct = default);

    Task<byte[]> DownloadAttachmentAsync(string messageId, string attachmentId, CancellationToken ct = default);

    /// <summary>The body as HTML (plain-text bodies come back as they are).</summary>
    Task<string?> GetBodyAsync(string messageId, CancellationToken ct = default);
}

/// <summary>How far the mailbox has been scanned without a gap.</summary>
/// <param name="ScannedThrough">Every mail received before this point has been looked at; new mail is fetched from here.</param>
public sealed record MailFetchState(DateTimeOffset ScannedThrough, DateTimeOffset UpdatedAt);

/// <summary>Port: keeps <see cref="MailFetchState"/> between runs, per mailbox (CLI and API share it).</summary>
public interface IMailFetchStateStore
{
    Task<MailFetchState?> GetAsync(CancellationToken ct = default);

    Task SaveAsync(MailFetchState state, CancellationToken ct = default);
}

/// <summary>Port: only one fetch per mailbox at a time, across processes (CLI and API).</summary>
public interface IMailFetchLock
{
    /// <summary>The lock, held until disposed; null when another fetch of the same mailbox is running.</summary>
    IDisposable? TryAcquire();
}

public sealed class MailFetchRunningException()
    : InvalidOperationException("A mail fetch for this mailbox is already running (in the web UI or the CLI).");

/// <summary>Port: interactive sign-in to the mailbox.</summary>
public interface IMailboxLogin
{
    /// <summary>Signs in, showing the user what to do through <paramref name="showMessage"/>. Returns the account name.</summary>
    Task<string> LoginAsync(Func<string, Task> showMessage, CancellationToken ct = default);
}

public sealed class MailNotSignedInException()
    : Exception("Not signed in to the mailbox. Run `bill-crawler mail login` first.");
