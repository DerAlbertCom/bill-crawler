using System.Runtime.CompilerServices;
using Azure.Core;
using Azure.Identity;
using BillCrawler.Core.Features.Mail;
using BillCrawler.Core.Shared.Storage;
using Microsoft.Extensions.Options;
using Microsoft.Graph;
using Microsoft.Graph.Models;

namespace BillCrawler.Infrastructure.Mail;

public enum MailAuthMode
{
    /// <summary>Delegated sign-in as a user via device code (works headless, e.g. over SSH). Default.</summary>
    DeviceCode,

    /// <summary>App-only with a client secret; needs the Mail.Read application permission and <see cref="GraphMailOptions.Mailbox"/>.</summary>
    ClientSecret,
}

/// <summary>Connection settings for Office 365. Shares the <c>Mail</c> config section with the business settings.</summary>
public sealed class GraphMailOptions
{
    public const string SectionName = "Mail";

    /// <summary>Directory (tenant) id or domain. <c>organizations</c> works for any work account in delegated mode.</summary>
    public string TenantId { get; set; } = "organizations";

    /// <summary>Application (client) id of the Entra app registration.</summary>
    public string ClientId { get; set; } = "";

    /// <summary>Only for <see cref="MailAuthMode.ClientSecret"/>. Keep it in user secrets or an environment variable.</summary>
    public string? ClientSecret { get; set; }

    public MailAuthMode AuthMode { get; set; } = MailAuthMode.DeviceCode;

    /// <summary>Mailbox address to read. Empty in delegated mode means the signed-in user's own mailbox; a shared mailbox needs Mail.Read.Shared.</summary>
    public string? Mailbox { get; set; }

    /// <summary>File-name-safe key of the mailbox read, for per-mailbox state and locks.</summary>
    public string MailboxKey => string.IsNullOrWhiteSpace(Mailbox)
        ? "me"
        : new string(Mailbox.Trim().ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '@' ? c : '_').ToArray());
}

/// <summary>Office 365 mailbox access through Microsoft Graph.</summary>
public sealed class GraphMailboxClient(IOptions<GraphMailOptions> options, IOptions<StorageOptions> storage) : IMailboxClient, IMailboxLogin
{
    private GraphServiceClient? _client;
    private string? _mailboxId;
    private readonly Dictionary<string, string?> _folderNames = [];

    /// <summary>System folders the fetch tells apart; their display names depend on the mailbox language.</summary>
    private static readonly string[] WellKnownFolders = ["sentitems", "deleteditems", "junkemail", "drafts", "archive", "outbox", "inbox"];

    private GraphMailOptions Options => options.Value;

    private string AuthRecordPath => Path.Combine(storage.Value.ResolvedDataDirectory, "auth", "graph-auth-record.json");

    private string[] Scopes => Options.AuthMode == MailAuthMode.ClientSecret
        ? ["https://graph.microsoft.com/.default"]
        : string.IsNullOrWhiteSpace(Options.Mailbox)
            ? ["https://graph.microsoft.com/Mail.Read", "https://graph.microsoft.com/User.Read"]
            : ["https://graph.microsoft.com/Mail.Read", "https://graph.microsoft.com/Mail.Read.Shared", "https://graph.microsoft.com/User.Read"];

    public async Task<string> LoginAsync(Func<string, Task> showMessage, CancellationToken ct = default)
    {
        EnsureConfigured();
        if (Options.AuthMode != MailAuthMode.DeviceCode)
            throw new InvalidOperationException("Login is only needed for Mail:AuthMode=DeviceCode.");

        var credential = CreateDeviceCodeCredential(record: null, (info, _) => showMessage(info.Message), allowInteractive: true);
        var record = await credential.AuthenticateAsync(new TokenRequestContext(Scopes), ct);

        Directory.CreateDirectory(Path.GetDirectoryName(AuthRecordPath)!);
        await using var file = File.Create(AuthRecordPath);
        await record.SerializeAsync(file, ct);
        return record.Username;
    }

    /// <summary>
    /// The attachments' names and sizes come with each page (<c>$expand</c>), so deciding whether a mail is an invoice
    /// candidate needs no request per mail. The content is never expanded.
    /// </summary>
    private static readonly string[] ExpandAttachments = ["attachments($select=id,name,contentType,size,isInline)"];

    private static readonly string[] MessageFields =
        ["id", "subject", "from", "receivedDateTime", "hasAttachments", "bodyPreview", "internetMessageId", "parentFolderId", "isDraft"];

    /// <summary>
    /// Messages per page. Each page costs about a second whatever its size, so this decides how fast a scan is
    /// (one month, 1,161 mails: 27 s at 50 per page with an attachment request per mail, 6 s at 500).
    /// </summary>
    private const int PageSize = 500;

    public async IAsyncEnumerable<MailSummary> ListMessagesAsync(DateTimeOffset since, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var mailbox = await MailboxAsync(ct);
        var wellKnown = await WellKnownFoldersAsync(mailbox, ct);
        // /messages spans all folders, Sent Items included. Filtering on the folder server-side is not combinable
        // with the date filter and sort, so the folder is compared here.
        var page = await mailbox.Messages.GetAsync(r =>
        {
            r.QueryParameters.Filter = $"receivedDateTime ge {since.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}";
            r.QueryParameters.Orderby = ["receivedDateTime asc"];
            r.QueryParameters.Select = MessageFields;
            r.QueryParameters.Expand = ExpandAttachments;
            r.QueryParameters.Top = PageSize;
        }, ct);

        await foreach (var mail in PagesAsync(mailbox, page, wellKnown, ct))
            yield return mail;
    }

    /// <summary>
    /// Searches the mailbox for the sender (KQL <c>from:</c>, which also finds a domain), so a fetch for one vendor reads
    /// a few mails instead of the whole mailbox. A search cannot be sorted, so the hits are sorted here, oldest first;
    /// the sender is checked again, since <c>from:</c> also matches display names.
    /// </summary>
    public async IAsyncEnumerable<MailSummary> ListMessagesFromAsync(string senderOrDomain, DateTimeOffset since,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var wanted = senderOrDomain.Trim().TrimStart('@', '.');
        if (wanted.Length == 0 || wanted.Any(c => char.IsWhiteSpace(c) || c is '"' or '\\'))
            throw new ArgumentException($"'{senderOrDomain}' is not a sender address or domain.");

        var mailbox = await MailboxAsync(ct);
        var wellKnown = await WellKnownFoldersAsync(mailbox, ct);
        var page = await mailbox.Messages.GetAsync(r =>
        {
            r.QueryParameters.Search = $"\"from:{wanted} AND received>={since.UtcDateTime:yyyy-MM-dd}\"";
            r.QueryParameters.Select = MessageFields;
            r.QueryParameters.Expand = ExpandAttachments;
            r.QueryParameters.Top = PageSize;
        }, ct);

        var hits = new List<MailSummary>();
        await foreach (var mail in PagesAsync(mailbox, page, wellKnown, ct))
        {
            if (mail.ReceivedAt >= since && IMailboxClient.IsFrom(mail.Sender, wanted))
                hits.Add(mail);
        }
        foreach (var mail in hits.OrderBy(m => m.ReceivedAt))
            yield return mail;
    }

    /// <summary>Ids of the system folders, mapped to their well-known names; also notes their display names.</summary>
    private async Task<Dictionary<string, string>> WellKnownFoldersAsync(Microsoft.Graph.Users.Item.UserItemRequestBuilder mailbox, CancellationToken ct)
    {
        var wellKnown = new Dictionary<string, string>();
        foreach (var name in WellKnownFolders)
        {
            try
            {
                if (await mailbox.MailFolders[name].GetAsync(r => r.QueryParameters.Select = ["id", "displayName"], ct) is { Id: { } id } folder)
                {
                    wellKnown[id] = name;
                    _folderNames[id] = folder.DisplayName;
                }
            }
            catch (Microsoft.Graph.Models.ODataErrors.ODataError)
            {
                // Not every mailbox has every folder (e.g. no archive).
            }
        }
        return wellKnown;
    }

    private async IAsyncEnumerable<MailSummary> PagesAsync(Microsoft.Graph.Users.Item.UserItemRequestBuilder mailbox, MessageCollectionResponse? page,
        Dictionary<string, string> wellKnown, [EnumeratorCancellation] CancellationToken ct)
    {
        while (page?.Value is not null)
        {
            foreach (var m in page.Value)
            {
                var folderId = m.ParentFolderId;
                var folderWellKnown = folderId is not null ? wellKnown.GetValueOrDefault(folderId) : null;
                yield return new MailSummary(m.Id!, m.InternetMessageId, m.From?.EmailAddress?.Address, m.Subject, m.BodyPreview, m.ReceivedDateTime, m.HasAttachments == true,
                    SentByMailbox: m.IsDraft == true || folderWellKnown == "sentitems",
                    Folder: folderId is null ? null : await FolderNameAsync(mailbox, folderId, ct),
                    WellKnownFolder: folderWellKnown,
                    Attachments: m.Attachments is { } attachments ? FileAttachments(attachments) : null);
            }

            if (page.OdataNextLink is not { } next)
                break;
            page = await mailbox.Messages.WithUrl(next).GetAsync(cancellationToken: ct);
        }
    }

    private static List<MailAttachmentInfo> FileAttachments(IEnumerable<Attachment> attachments) => attachments
        .Where(a => a.OdataType == "#microsoft.graph.fileAttachment")
        .Select(a => new MailAttachmentInfo(a.Id!, a.Name ?? "attachment", a.ContentType ?? "application/octet-stream", a.Size ?? 0, a.IsInline == true))
        .ToList();

    /// <summary>Display name of a folder, looked up once per folder.</summary>
    private async Task<string?> FolderNameAsync(Microsoft.Graph.Users.Item.UserItemRequestBuilder mailbox, string folderId, CancellationToken ct)
    {
        if (_folderNames.TryGetValue(folderId, out var name))
            return name;
        try
        {
            name = (await mailbox.MailFolders[folderId].GetAsync(r => r.QueryParameters.Select = ["displayName"], ct))?.DisplayName;
        }
        catch (Microsoft.Graph.Models.ODataErrors.ODataError)
        {
            name = null;
        }
        _folderNames[folderId] = name;
        return name;
    }

    public async Task<IReadOnlyList<MailAttachmentInfo>> ListAttachmentsAsync(string messageId, CancellationToken ct = default)
    {
        var mailbox = await MailboxAsync(ct);
        var response = await mailbox.Messages[messageId].Attachments.GetAsync(r => r.QueryParameters.Select = ["id", "name", "contentType", "size", "isInline"], ct);
        return FileAttachments(response?.Value ?? []);
    }

    public async Task<byte[]> DownloadAttachmentAsync(string messageId, string attachmentId, CancellationToken ct = default)
    {
        var mailbox = await MailboxAsync(ct);
        var attachment = await mailbox.Messages[messageId].Attachments[attachmentId].GetAsync(cancellationToken: ct);
        return attachment is FileAttachment { ContentBytes: { } bytes }
            ? bytes
            : throw new InvalidOperationException($"Attachment {attachmentId} has no file content.");
    }

    public async Task<string?> GetBodyAsync(string messageId, CancellationToken ct = default)
    {
        var mailbox = await MailboxAsync(ct);
        var message = await mailbox.Messages[messageId].GetAsync(r => r.QueryParameters.Select = ["body"], ct);
        return message?.Body?.Content;
    }

    private async Task<Microsoft.Graph.Users.Item.UserItemRequestBuilder> MailboxAsync(CancellationToken ct)
    {
        _client ??= await CreateClientAsync(ct);
        if (_mailboxId is null)
        {
            if (!string.IsNullOrWhiteSpace(Options.Mailbox))
            {
                _mailboxId = Options.Mailbox;
            }
            else
            {
                var me = await _client.Me.GetAsync(r => r.QueryParameters.Select = ["id"], ct);
                _mailboxId = me?.Id ?? throw new InvalidOperationException("Could not resolve the signed-in user's mailbox.");
            }
        }
        return _client.Users[_mailboxId];
    }

    /// <summary>A Graph client that never prompts; without a stored sign-in it throws <see cref="MailNotSignedInException"/>.</summary>
    private async Task<GraphServiceClient> CreateClientAsync(CancellationToken ct)
    {
        EnsureConfigured();
        TokenCredential credential;
        if (Options.AuthMode == MailAuthMode.ClientSecret)
        {
            if (string.IsNullOrWhiteSpace(Options.ClientSecret) || string.IsNullOrWhiteSpace(Options.Mailbox))
                throw new InvalidOperationException("Mail:ClientSecret and Mail:Mailbox are required for Mail:AuthMode=ClientSecret.");
            credential = new ClientSecretCredential(Options.TenantId, Options.ClientId, Options.ClientSecret);
        }
        else
        {
            if (!File.Exists(AuthRecordPath))
                throw new MailNotSignedInException();
            await using var file = File.OpenRead(AuthRecordPath);
            var record = await AuthenticationRecord.DeserializeAsync(file, ct);
            credential = CreateDeviceCodeCredential(record, showCode: null, allowInteractive: false);
        }
        return new GraphServiceClient(credential, Scopes);
    }

    private DeviceCodeCredential CreateDeviceCodeCredential(AuthenticationRecord? record, Func<DeviceCodeInfo, CancellationToken, Task>? showCode, bool allowInteractive) =>
        new(new DeviceCodeCredentialOptions
        {
            TenantId = Options.TenantId,
            ClientId = Options.ClientId,
            AuthenticationRecord = record,
            DisableAutomaticAuthentication = !allowInteractive,
            DeviceCodeCallback = showCode ?? ((_, _) => throw new MailNotSignedInException()),
            // Uses the OS keyring when available (libsecret on Linux) and falls back to a plain file otherwise.
            TokenCachePersistenceOptions = new TokenCachePersistenceOptions { Name = "bill-crawler", UnsafeAllowUnencryptedStorage = true },
        });

    private void EnsureConfigured()
    {
        if (string.IsNullOrWhiteSpace(Options.ClientId))
            throw new InvalidOperationException("Mail:ClientId is not set. Register an app in Microsoft Entra ID first (see docs/setup-office365.md).");
    }
}
