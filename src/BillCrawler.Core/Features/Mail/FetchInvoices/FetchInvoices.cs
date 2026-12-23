using System.Text;
using BillCrawler.Core.Shared.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BillCrawler.Core.Features.Mail.FetchInvoices;

/// <summary>
/// Slice: scan the mailbox for received invoice mails and store their PDF, image and e-invoice XML attachments plus
/// the mail body. Mails the mailbox sent itself are ignored; mails already stored are skipped, so the fetch can run
/// again and again.
/// </summary>
public static class FetchInvoices
{
    public sealed record Command(DateTimeOffset? Since = null, int MaxMessages = 500, bool DryRun = false);

    public sealed record FoundMail(DateTimeOffset? ReceivedAt, string? Sender, string? Subject, IReadOnlyList<string> Files, bool AlreadyStored);

    public sealed record Result(int Scanned, int Candidates, int Saved, int AlreadyStored, IReadOnlyList<FoundMail> Mails);

    public sealed class Handler(IMailboxClient mailbox, IDocumentStore store, IOptions<MailFetchOptions> options, ILogger<Handler> logger) : IHandler
    {
        public async Task<Result> HandleAsync(Command command, CancellationToken ct)
        {
            var keywords = options.Value.Keywords;
            var since = command.Since ?? DateTimeOffset.UtcNow.AddDays(-options.Value.DefaultLookbackDays);
            var scanned = 0;
            var saved = 0;
            var alreadyStored = 0;
            var found = new List<FoundMail>();

            await foreach (var mail in mailbox.ListMessagesAsync(since, ct))
            {
                if (++scanned > command.MaxMessages)
                {
                    scanned--;
                    break;
                }

                // Invoices the mailbox owner sent are their own (outgoing) invoices, not bills to collect.
                if (mail.SentByMailbox)
                    continue;

                var source = new SourceInfo("mail", mail.InternetMessageId ?? mail.Id, mail.Sender, mail.Subject, mail.ReceivedAt);

                // Only invoice candidates are ever stored, so a stored mail needs no further look.
                if (store.Exists(source))
                {
                    alreadyStored++;
                    found.Add(new FoundMail(mail.ReceivedAt, mail.Sender, mail.Subject, [], true));
                    continue;
                }

                var attachments = mail.HasAttachments
                    ? (await mailbox.ListAttachmentsAsync(mail.Id, ct)).Where(InvoiceMailRules.IsInvoiceAttachment).ToList()
                    : [];
                if (!InvoiceMailRules.IsCandidate(keywords, mail, attachments))
                    continue;

                if (command.DryRun)
                {
                    found.Add(new FoundMail(mail.ReceivedAt, mail.Sender, mail.Subject, attachments.Select(a => a.Name).ToList(), false));
                    continue;
                }

                var files = new List<IncomingFile>();
                foreach (var attachment in attachments)
                    files.Add(new IncomingFile(attachment.Name, attachment.ContentType, await mailbox.DownloadAttachmentAsync(mail.Id, attachment.Id, ct)));

                // The body is kept too: some vendors put the invoice in the mail itself or only link to it.
                if (await mailbox.GetBodyAsync(mail.Id, ct) is { Length: > 0 } body)
                    files.Add(new IncomingFile("message.mail.html", "text/html; charset=utf-8", Encoding.UTF8.GetBytes(body)));

                await store.SaveAsync(source, files, ct);
                saved++;
                found.Add(new FoundMail(mail.ReceivedAt, mail.Sender, mail.Subject, files.Select(f => f.FileName).ToList(), false));
                logger.LogInformation("Stored {Count} file(s) from '{Subject}' ({Sender})", files.Count, mail.Subject, mail.Sender);
            }

            return new Result(scanned, found.Count, saved, alreadyStored, found);
        }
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
