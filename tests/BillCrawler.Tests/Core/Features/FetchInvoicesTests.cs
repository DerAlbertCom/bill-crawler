using System.Runtime.CompilerServices;
using BillCrawler.Core.Features.Mail;
using BillCrawler.Core.Features.Mail.FetchInvoices;
using BillCrawler.Core.Shared.Classification;
using BillCrawler.Core.Shared.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace BillCrawler.Tests.Core.Features;

public class FetchInvoicesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Skips_invoices_the_mailbox_sent_itself()
    {
        var received = Mail("1", "Ihre Rechnung", Now.AddHours(-2));
        var sent = Mail("2", "Rechnung Leistungen Dezember", Now.AddHours(-1)) with { Sender = "me@me.de", SentByMailbox = true };
        var (handler, store, _, _) = Create([received, sent]);

        var result = await handler.HandleAsync(new FetchInvoices.Command(), CancellationToken.None);

        Assert.Equal(1, result.Saved);
        Assert.Equal(["Ihre Rechnung"], store.Saved.Select(s => s.Subject));
        // The stored item goes along, so login-free portals (Paddle) can follow the links in exactly the new mails.
        Assert.Equal(store.Saved, result.Mails.Select(m => m.Stored).OfType<SourceInfo>());
    }

    [Fact]
    public async Task First_fetch_looks_back_the_default_days_and_remembers_how_far_it_scanned()
    {
        var last = Now.AddHours(-1);
        var (handler, _, state, mailbox) = Create([Mail("1", "Rechnung", Now.AddDays(-3)), Mail("2", "Newsletter", last)]);

        var result = await handler.HandleAsync(new FetchInvoices.Command(), CancellationToken.None);

        Assert.Equal(Now.AddDays(-90), mailbox.LastSince);
        Assert.Equal(last, result.ScannedThrough);
        Assert.Equal(last, state.State?.ScannedThrough);
        Assert.False(result.More);
    }

    [Fact]
    public async Task Fetching_new_mail_continues_where_the_last_fetch_stopped()
    {
        var mark = Now.AddDays(-2);
        var (handler, store, state, mailbox) = Create([Mail("old", "Rechnung alt", Now.AddDays(-5)), Mail("new", "Rechnung neu", Now.AddDays(-1))]);
        state.State = new MailFetchState(mark, mark);

        await handler.HandleAsync(new FetchInvoices.Command(), CancellationToken.None);

        Assert.Equal(mark, mailbox.LastSince);
        Assert.Equal(["Rechnung neu"], store.Saved.Select(s => s.Subject));
    }

    [Fact]
    public async Task A_run_that_hits_the_limit_says_so_and_the_next_one_continues()
    {
        var mails = Enumerable.Range(1, 5).Select(i => Mail($"{i}", $"Rechnung {i}", Now.AddDays(-10 + i))).ToArray();
        var (handler, store, state, _) = Create(mails);

        var first = await handler.HandleAsync(new FetchInvoices.Command(MaxMessages: 3), CancellationToken.None);
        Assert.True(first.More);
        Assert.Equal(mails[2].ReceivedAt, first.ScannedThrough);
        Assert.Equal(mails[2].ReceivedAt, state.State?.ScannedThrough);

        var second = await handler.HandleAsync(new FetchInvoices.Command(MaxMessages: 3), CancellationToken.None);
        Assert.False(second.More);
        Assert.Equal(1, second.AlreadyStored); // the mail at the mark is looked at again, but not stored twice
        Assert.Equal(5, store.Saved.Count);
    }

    [Fact]
    public async Task Fetching_from_an_older_date_collects_old_mail_without_moving_the_mark_back()
    {
        var mark = Now.AddDays(-1);
        var (handler, store, state, mailbox) = Create([Mail("old", "Rechnung 2024", new DateTimeOffset(2024, 3, 1, 0, 0, 0, TimeSpan.Zero))]);
        state.State = new MailFetchState(mark, mark);

        var since = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);
        await handler.HandleAsync(new FetchInvoices.Command(since), CancellationToken.None);

        Assert.Equal(since, mailbox.LastSince);
        Assert.Equal(["Rechnung 2024"], store.Saved.Select(s => s.Subject));
        Assert.Equal(mark, state.State?.ScannedThrough);
    }

    [Fact]
    public async Task Fetching_from_a_date_after_the_mark_leaves_the_gap_to_the_next_new_mail_fetch()
    {
        var mark = Now.AddDays(-30);
        var (handler, _, state, _) = Create([Mail("1", "Rechnung", Now.AddDays(-1))]);
        state.State = new MailFetchState(mark, mark);

        await handler.HandleAsync(new FetchInvoices.Command(Now.AddDays(-2)), CancellationToken.None);

        Assert.Equal(mark, state.State?.ScannedThrough);
    }

    [Fact]
    public async Task A_dry_run_does_not_move_the_mark()
    {
        var (handler, store, state, _) = Create([Mail("1", "Rechnung", Now.AddDays(-1))]);

        var result = await handler.HandleAsync(new FetchInvoices.Command(DryRun: true), CancellationToken.None);

        Assert.Equal(1, result.Candidates);
        Assert.Empty(store.Saved);
        Assert.Null(state.State);
    }

    [Fact]
    public async Task Skips_mails_in_deleted_items_and_junk_and_records_the_folder_of_the_others()
    {
        var (handler, store, _, _) = Create([
            Mail("1", "Rechnung Inbox", Now.AddHours(-3)) with { Folder = "Posteingang", WellKnownFolder = "inbox" },
            Mail("2", "Receipt scam", Now.AddHours(-2)) with { Folder = "Gelöschte Elemente", WellKnownFolder = "deleteditems" },
            Mail("3", "Rechnung Spam", Now.AddHours(-1)) with { Folder = "Junk-E-Mail", WellKnownFolder = "junkemail" },
        ]);

        var result = await handler.HandleAsync(new FetchInvoices.Command(), CancellationToken.None);

        Assert.Equal(2, result.SkippedInFolders);
        var saved = Assert.Single(store.Saved);
        Assert.Equal("Posteingang", saved.Folder);
    }

    [Fact]
    public async Task Notes_the_folder_of_a_mail_that_is_already_stored()
    {
        var mail = Mail("1", "Rechnung", Now.AddHours(-1));
        var (handler, store, _, _) = Create([mail with { Folder = "Bestellungen", WellKnownFolder = null }]);
        store.Saved.Add(new SourceInfo("mail", mail.InternetMessageId!, mail.Sender, mail.Subject, mail.ReceivedAt));

        var result = await handler.HandleAsync(new FetchInvoices.Command(), CancellationToken.None);

        Assert.Equal(1, result.AlreadyStored);
        Assert.Equal("Bestellungen", Assert.Single(store.Saved).Folder);
    }

    [Fact]
    public async Task A_collect_rule_collects_mails_without_invoice_keywords()
    {
        var overview = Mail("1", "Q-Park Übersicht der Parkvorgänge November 2026", Now.AddHours(-3)) with { Sender = "noreply@q-park.com" };
        var otherSubject = Mail("2", "Q-Park Newsletter", Now.AddHours(-2)) with { Sender = "noreply@q-park.com" };
        var otherSender = Mail("3", "Übersicht der Parkvorgänge", Now.AddHours(-1));
        var rule = new CollectRule("q-park", null, "q-park.com", "Übersicht der Parkvorgänge", DocumentType.Statement, Now);
        var (handler, store, _, _) = Create([overview, otherSubject, otherSender], rule);

        var result = await handler.HandleAsync(new FetchInvoices.Command(), CancellationToken.None);

        Assert.Equal(1, result.Saved);
        Assert.Equal([overview.Subject], store.Saved.Select(s => s.Subject));
    }

    [Fact]
    public async Task Attachment_names_from_the_listing_need_no_request_per_mail()
    {
        MailAttachmentInfo Pdf(string name) => new("a", name, "application/pdf", 50_000, false);
        var (handler, store, _, mailbox) = Create([
            Mail("1", "Ihr Dokument", Now.AddHours(-3)) with { HasAttachments = true, Attachments = [Pdf("Rechnung_4711.pdf")] },
            Mail("2", "Fotos vom Wochenende", Now.AddHours(-2)) with { HasAttachments = true, Attachments = [Pdf("Album.pdf")] },
            Mail("3", "Newsletter", Now.AddHours(-1)),
        ]);

        await handler.HandleAsync(new FetchInvoices.Command(), CancellationToken.None);

        Assert.Equal(["Ihr Dokument"], store.Saved.Select(s => s.Subject));
        Assert.Empty(mailbox.AttachmentLookups);
    }

    [Fact]
    public async Task Without_attachment_names_in_the_listing_mails_without_attachments_are_not_looked_up()
    {
        var (handler, _, _, mailbox) = Create([
            Mail("1", "Ihre Rechnung", Now.AddHours(-3)) with { HasAttachments = true },
            Mail("2", "Dokumente", Now.AddHours(-2)) with { HasAttachments = true },
            Mail("3", "Newsletter", Now.AddHours(-1)),
        ]);

        await handler.HandleAsync(new FetchInvoices.Command(DryRun: true), CancellationToken.None);

        // Mail 1 needs its attachments to download them, mail 2 to check their names; mail 3 has none.
        Assert.Equal(["1", "2"], mailbox.AttachmentLookups);
    }

    [Fact]
    public async Task A_fetch_for_one_collect_rule_reads_only_its_sender_and_keeps_the_mark()
    {
        var mark = Now.AddDays(-1);
        var rule = new CollectRule("q-park", null, "q-park.com", "Übersicht der Parkvorgänge", DocumentType.Statement, Now);
        var (handler, store, state, _) = Create([
            Mail("1", "Q-Park Übersicht der Parkvorgänge Oktober 2026", Now.AddDays(-50)) with { Sender = "noreply@q-park.com" },
            Mail("2", "Ihre Rechnung", Now.AddDays(-40)),
            Mail("3", "Q-Park Übersicht der Parkvorgänge November 2026", Now.AddDays(-20)) with { Sender = "noreply@q-park.com" },
        ], rule);
        state.State = new MailFetchState(mark, mark);

        var result = await handler.HandleAsync(new FetchInvoices.Command(Now.AddDays(-60), CollectRuleId: "q-park"), CancellationToken.None);

        Assert.Equal(2, result.Scanned);
        Assert.Equal(["1", "3"], store.Saved.Select(s => s.SourceId.Trim('<', '>').Split('@')[0]));
        Assert.Equal(mark, state.State?.ScannedThrough);
    }

    [Fact]
    public async Task A_fetch_for_an_unknown_collect_rule_fails()
    {
        var (handler, _, _, _) = Create([]);

        await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            handler.HandleAsync(new FetchInvoices.Command(CollectRuleId: "nope"), CancellationToken.None));
    }

    private static MailSummary Mail(string id, string subject, DateTimeOffset receivedAt) =>
        new(id, $"<{id}@vendor.de>", "billing@vendor.de", subject, null, receivedAt, false);

    private static (FetchInvoices.Handler, RecordingStore, MemoryState, FakeMailbox) Create(MailSummary[] mails, params CollectRule[] collectRules)
    {
        var store = new RecordingStore();
        var state = new MemoryState();
        var mailbox = new FakeMailbox(mails);
        var handler = new FetchInvoices.Handler(mailbox, store, state, new FixedCollectRules(collectRules), Options.Create(new MailFetchOptions()), new FixedTime(Now),
            NullLogger<FetchInvoices.Handler>.Instance);
        return (handler, store, state, mailbox);
    }

    private sealed class FixedCollectRules(IReadOnlyList<CollectRule> rules) : ICollectRuleStore
    {
        public Task<IReadOnlyList<CollectRule>> ListAsync(CancellationToken ct = default) => Task.FromResult(rules);
        public Task SaveAsync(CollectRule rule, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> DeleteAsync(string id, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class MemoryState : IMailFetchStateStore
    {
        public MailFetchState? State { get; set; }

        public Task<MailFetchState?> GetAsync(CancellationToken ct = default) => Task.FromResult(State);

        public Task SaveAsync(MailFetchState state, CancellationToken ct = default)
        {
            State = state;
            return Task.CompletedTask;
        }
    }

    /// <summary>Behaves like Graph: only mails on or after <c>since</c>, oldest first.</summary>
    private sealed class FakeMailbox(MailSummary[] mails) : IMailboxClient
    {
        public DateTimeOffset? LastSince { get; private set; }

        public async IAsyncEnumerable<MailSummary> ListMessagesAsync(DateTimeOffset since, [EnumeratorCancellation] CancellationToken ct = default)
        {
            LastSince = since;
            foreach (var mail in mails.Where(m => m.ReceivedAt >= since).OrderBy(m => m.ReceivedAt))
                yield return mail;
            await Task.CompletedTask;
        }

        public List<string> AttachmentLookups { get; } = [];

        public Task<IReadOnlyList<MailAttachmentInfo>> ListAttachmentsAsync(string messageId, CancellationToken ct = default)
        {
            AttachmentLookups.Add(messageId);
            return Task.FromResult<IReadOnlyList<MailAttachmentInfo>>([]);
        }

        public Task<byte[]> DownloadAttachmentAsync(string messageId, string attachmentId, CancellationToken ct = default) =>
            Task.FromResult<byte[]>([1, 2, 3]);

        public Task<string?> GetBodyAsync(string messageId, CancellationToken ct = default) => Task.FromResult<string?>("<p>Rechnung</p>");
    }

    private sealed class RecordingStore : IDocumentStore
    {
        public List<SourceInfo> Saved { get; } = [];

        public bool Exists(SourceInfo source) => Saved.Any(s => s.SourceType == source.SourceType && s.SourceId == source.SourceId);

        public Task<SourceInfo?> GetSourceAsync(SourceInfo source, CancellationToken ct = default) =>
            Task.FromResult(Saved.FirstOrDefault(s => s.SourceType == source.SourceType && s.SourceId == source.SourceId));

        public Task UpdateSourceAsync(SourceInfo source, CancellationToken ct = default)
        {
            Saved[Saved.FindIndex(s => s.SourceType == source.SourceType && s.SourceId == source.SourceId)] = source;
            return Task.CompletedTask;
        }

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
