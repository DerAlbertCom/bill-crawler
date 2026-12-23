using System.Text;
using BillCrawler.Core.Shared.Classification;
using BillCrawler.Core.Shared.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BillCrawler.Core.Features.Mail.FetchInvoices;

/// <summary>
/// Slice: scan the mailbox for received invoice mails (invoice keywords, or a <see cref="CollectRule"/>) and store their PDF, image and e-invoice XML attachments plus
/// the mail body. Mails the mailbox sent itself are ignored; mails already stored are skipped, so the fetch can run
/// again and again.
/// <para>
/// Without a start date a fetch picks up new mail: it continues where the gap-free scan of the mailbox stopped
/// (<see cref="MailFetchState"/>), or looks back <see cref="MailFetchOptions.DefaultLookbackDays"/> the first time.
/// With a start date it (also) collects older mail from that date on. Mails are scanned oldest first, so a run that
/// hits <see cref="Command.MaxMessages"/> returns <see cref="Result.More"/> and can be continued from
/// <see cref="Result.ScannedThrough"/>.
/// </para>
/// </summary>
public static class FetchInvoices
{
    /// <param name="Since">Scan mails received on or after this point. Null: new mail since the last fetch.</param>
    public sealed record Command(DateTimeOffset? Since = null, int MaxMessages = 500, bool DryRun = false);

    /// <param name="Stored">The stored item, for a mail this run saved; null for known mails and in a dry run.</param>
    public sealed record FoundMail(DateTimeOffset? ReceivedAt, string? Sender, string? Subject, IReadOnlyList<string> Files, bool AlreadyStored,
        SourceInfo? Stored = null);

    /// <summary>Running figures of one run, reported after every mail.</summary>
    public sealed record Progress(int Scanned, int Saved, int AlreadyStored, DateTimeOffset? ScannedThrough, int SkippedInFolders = 0);

    /// <param name="Since">Where this run started.</param>
    /// <param name="ScannedThrough">Received time of the last mail looked at; continue from here when <paramref name="More"/>.</param>
    /// <param name="More">The run stopped at <see cref="Command.MaxMessages"/> and there is more mail to scan.</param>
    /// <param name="SkippedInFolders">Mails left out because their folder is in <see cref="MailFetchOptions.SkipFolders"/>.</param>
    public sealed record Result(
        int Scanned,
        int Candidates,
        int Saved,
        int AlreadyStored,
        IReadOnlyList<FoundMail> Mails,
        DateTimeOffset Since = default,
        DateTimeOffset? ScannedThrough = null,
        bool More = false,
        int SkippedInFolders = 0);

    public sealed class Handler(
        IMailboxClient mailbox,
        IDocumentStore store,
        IMailFetchStateStore stateStore,
        ICollectRuleStore collectRules,
        IOptions<MailFetchOptions> options,
        TimeProvider time,
        ILogger<Handler> logger) : IHandler
    {
        /// <summary>How often a long run saves its progress, so a cancelled or failed run need not start over.</summary>
        private const int CheckpointEvery = 50;

        public Task<Result> HandleAsync(Command command, CancellationToken ct) => HandleAsync(command, null, ct);

        public async Task<Result> HandleAsync(Command command, IProgress<Progress>? progress, CancellationToken ct)
        {
            var keywords = options.Value.Keywords;
            var collect = await collectRules.ListAsync(ct);
            var state = await stateStore.GetAsync(ct);
            var since = command.Since ?? state?.ScannedThrough ?? time.GetUtcNow().AddDays(-options.Value.DefaultLookbackDays);
            // A run moves the "scanned through" mark only when it starts inside the range that is already scanned
            // without a gap: a fetch from a date after the mark would otherwise hide the mails in between.
            var tracksState = !command.DryRun && (state is null || since <= state.ScannedThrough);

            var scanned = 0;
            var saved = 0;
            var alreadyStored = 0;
            var skippedInFolders = 0;
            var skipFolders = options.Value.SkipFolders.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var more = false;
            DateTimeOffset? scannedThrough = null;
            var found = new List<FoundMail>();

            await foreach (var mail in mailbox.ListMessagesAsync(since, ct))
            {
                if (scanned >= command.MaxMessages)
                {
                    more = true;
                    break;
                }
                scanned++;

                await HandleMailAsync(mail);
                scannedThrough = mail.ReceivedAt ?? scannedThrough;
                progress?.Report(new Progress(scanned, saved, alreadyStored, scannedThrough, skippedInFolders));

                if (tracksState && scanned % CheckpointEvery == 0)
                    await SaveStateAsync();
            }

            if (tracksState)
                await SaveStateAsync();

            return new Result(scanned, found.Count, saved, alreadyStored, found, since, scannedThrough, more, skippedInFolders);

            async Task SaveStateAsync()
            {
                var through = scannedThrough ?? since;
                if (state is not null && state.ScannedThrough >= through)
                    return;
                state = new MailFetchState(through, time.GetUtcNow());
                await stateStore.SaveAsync(state, ct);
            }

            async Task HandleMailAsync(MailSummary mail)
            {
                // Invoices the mailbox owner sent are their own (outgoing) invoices, not bills to collect.
                if (mail.SentByMailbox)
                    return;

                var source = new SourceInfo("mail", mail.InternetMessageId ?? mail.Id, mail.Sender, mail.Subject, mail.ReceivedAt, mail.Folder);

                // Only invoice candidates are ever stored, so a stored mail needs no further look, apart from
                // noting the folder it is in now (mails stored before folders were recorded get theirs here).
                if (store.Exists(source))
                {
                    alreadyStored++;
                    found.Add(new FoundMail(mail.ReceivedAt, mail.Sender, mail.Subject, [], true));
                    if (!command.DryRun && mail.Folder is not null && await store.GetSourceAsync(source, ct) is { } stored && stored.Folder != mail.Folder)
                        await store.UpdateSourceAsync(stored with { Folder = mail.Folder }, ct);
                    return;
                }

                // Deleted Items and Junk by default: what the user threw away, and spam dressed up as receipts.
                if (mail.WellKnownFolder is { } wellKnown && skipFolders.Contains(wellKnown))
                {
                    skippedInFolders++;
                    return;
                }

                var attachments = mail.HasAttachments
                    ? (await mailbox.ListAttachmentsAsync(mail.Id, ct)).Where(InvoiceMailRules.IsInvoiceAttachment).ToList()
                    : [];
                if (!InvoiceMailRules.IsCandidate(keywords, mail, attachments) && CollectRule.FindMatch(collect, source) is null)
                    return;

                if (command.DryRun)
                {
                    found.Add(new FoundMail(mail.ReceivedAt, mail.Sender, mail.Subject, attachments.Select(a => a.Name).ToList(), false));
                    return;
                }

                var files = new List<IncomingFile>();
                foreach (var attachment in attachments)
                    files.Add(new IncomingFile(attachment.Name, attachment.ContentType, await mailbox.DownloadAttachmentAsync(mail.Id, attachment.Id, ct)));

                // The body is kept too: some vendors put the invoice in the mail itself or only link to it.
                if (await mailbox.GetBodyAsync(mail.Id, ct) is { Length: > 0 } body)
                    files.Add(new IncomingFile("message.mail.html", "text/html; charset=utf-8", Encoding.UTF8.GetBytes(body)));

                await store.SaveAsync(source, files, ct);
                saved++;
                found.Add(new FoundMail(mail.ReceivedAt, mail.Sender, mail.Subject, files.Select(f => f.FileName).ToList(), false, source));
                logger.LogInformation("Stored {Count} file(s) from '{Subject}' ({Sender})", files.Count, mail.Subject, mail.Sender);
            }
        }
    }

    /// <summary>Gets how far new mail has been fetched, for showing it to the user.</summary>
    public sealed class StateHandler(IMailFetchStateStore stateStore) : IHandler
    {
        public Task<MailFetchState?> HandleAsync(CancellationToken ct) => stateStore.GetAsync(ct);
    }

    /// <summary>Which mails and attachments count as invoices.</summary>
    internal static class InvoiceMailRules
    {
        /// <summary>Images below this size are usually logos or tracking pixels, not scanned invoices.</summary>
        public const int MinImageBytes = 20_000;

        public static bool IsInvoiceAttachment(MailAttachmentInfo a) => CollectedDocument.KindFromFileName(a.Name, a.ContentType) switch
        {
            DocumentKind.Pdf or DocumentKind.EInvoiceXml => true,
            DocumentKind.Image => !a.IsInline && a.Size >= MinImageBytes,
            _ => false,
        };

        public static bool IsCandidate(IReadOnlyList<string> keywords, MailSummary mail, IReadOnlyList<MailAttachmentInfo> invoiceAttachments) =>
            ContainsKeyword(keywords, mail.Subject, mail.Preview) ||
            invoiceAttachments.Any(a => ContainsKeyword(keywords, a.Name) || a.Name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase));

        public static bool ContainsKeyword(IEnumerable<string> keywords, params string?[] texts) =>
            texts.Any(t => !string.IsNullOrEmpty(t) && keywords.Any(k => t.Contains(k, StringComparison.OrdinalIgnoreCase)));
    }
}
