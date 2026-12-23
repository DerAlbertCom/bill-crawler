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
}

/// <summary>Office 365 mailbox access through Microsoft Graph.</summary>
public sealed class GraphMailboxClient(IOptions<GraphMailOptions> options, IOptions<StorageOptions> storage) : IMailboxClient, IMailboxLogin
{
    private GraphServiceClient? _client;
    private string? _mailboxId;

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

    public async IAsyncEnumerable<MailSummary> ListMessagesAsync(DateTimeOffset since, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var mailbox = await MailboxAsync(ct);
        var messages = mailbox.Messages;
        // /messages spans all folders, Sent Items included. Filtering on the folder server-side is not combinable
        // with the date filter and sort, so the folder is compared here.
        var sentItems = await mailbox.MailFolders["sentitems"].GetAsync(r => r.QueryParameters.Select = ["id"], ct);
        var page = await messages.GetAsync(r =>
        {
            r.QueryParameters.Filter = $"receivedDateTime ge {since.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}";
            r.QueryParameters.Orderby = ["receivedDateTime desc"];
            r.QueryParameters.Select = ["id", "subject", "from", "receivedDateTime", "hasAttachments", "bodyPreview", "internetMessageId", "parentFolderId", "isDraft"];
            r.QueryParameters.Top = 50;
        }, ct);

        while (page?.Value is not null)
        {
            foreach (var m in page.Value)
                yield return new MailSummary(m.Id!, m.InternetMessageId, m.From?.EmailAddress?.Address, m.Subject, m.BodyPreview, m.ReceivedDateTime, m.HasAttachments == true,
                    SentByMailbox: m.IsDraft == true || (sentItems?.Id is { } sentId && m.ParentFolderId == sentId));

            if (page.OdataNextLink is not { } next)
                break;
            page = await messages.WithUrl(next).GetAsync(cancellationToken: ct);
        }
    }

    public async Task<IReadOnlyList<MailAttachmentInfo>> ListAttachmentsAsync(string messageId, CancellationToken ct = default)
    {
        var mailbox = await MailboxAsync(ct);
        var response = await mailbox.Messages[messageId].Attachments.GetAsync(r => r.QueryParameters.Select = ["id", "name", "contentType", "size", "isInline"], ct);
        return (response?.Value ?? [])
            .Where(a => a.OdataType == "#microsoft.graph.fileAttachment")
            .Select(a => new MailAttachmentInfo(a.Id!, a.Name ?? "attachment", a.ContentType ?? "application/octet-stream", a.Size ?? 0, a.IsInline == true))
            .ToList();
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
