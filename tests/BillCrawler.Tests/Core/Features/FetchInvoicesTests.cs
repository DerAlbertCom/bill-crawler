using System.Runtime.CompilerServices;
using BillCrawler.Core.Features.Mail;
using BillCrawler.Core.Features.Mail.FetchInvoices;
using BillCrawler.Core.Shared.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace BillCrawler.Tests.Core.Features;

public class FetchInvoicesTests
{
    [Fact]
    public async Task Skips_invoices_the_mailbox_sent_itself()
    {
        var received = new MailSummary("1", "<a@vendor.de>", "billing@vendor.de", "Ihre Rechnung", null, DateTimeOffset.UtcNow, false);
        var sent = new MailSummary("2", "<b@me.de>", "me@me.de", "Rechnung Leistungen Dezember", null, DateTimeOffset.UtcNow, false, SentByMailbox: true);
        var store = new RecordingStore();
        var handler = new FetchInvoices.Handler(new FakeMailbox(received, sent), store, Options.Create(new MailFetchOptions()),
            NullLogger<FetchInvoices.Handler>.Instance);

        var result = await handler.HandleAsync(new FetchInvoices.Command(), CancellationToken.None);

        Assert.Equal(1, result.Saved);
        Assert.Equal(["Ihre Rechnung"], store.Saved.Select(s => s.Subject));
    }

    private sealed class FakeMailbox(params MailSummary[] mails) : IMailboxClient
    {
        public async IAsyncEnumerable<MailSummary> ListMessagesAsync(DateTimeOffset since, [EnumeratorCancellation] CancellationToken ct = default)
        {
            foreach (var mail in mails)
                yield return mail;
            await Task.CompletedTask;
        }

        public Task<IReadOnlyList<MailAttachmentInfo>> ListAttachmentsAsync(string messageId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<MailAttachmentInfo>>([]);

        public Task<byte[]> DownloadAttachmentAsync(string messageId, string attachmentId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<string?> GetBodyAsync(string messageId, CancellationToken ct = default) => Task.FromResult<string?>("<p>Rechnung</p>");
    }

    private sealed class RecordingStore : IDocumentStore
    {
        public List<SourceInfo> Saved { get; } = [];

        public bool Exists(SourceInfo source) => false;

        public Task<IReadOnlyList<CollectedDocument>> SaveAsync(SourceInfo source, IReadOnlyList<IncomingFile> files, CancellationToken ct = default)
        {
            Saved.Add(source);
            return Task.FromResult<IReadOnlyList<CollectedDocument>>([]);
        }

        public IAsyncEnumerable<CollectedDocument> ListAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<CollectedDocument?> GetAsync(string id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SaveResultAsync(CollectedDocument document, ProcessingResult result, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ProcessingResult?> GetResultAsync(CollectedDocument document, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
