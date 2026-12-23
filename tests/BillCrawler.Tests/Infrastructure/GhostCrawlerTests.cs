using System.Text.Json.Nodes;
using BillCrawler.Core.Features.Mail;
using BillCrawler.Infrastructure.Portals;
using BillCrawler.Infrastructure.Portals.Ghost;

namespace BillCrawler.Tests.Infrastructure;

public class GhostCrawlerTests
{
    // Shape of billing.ghost.org/api/get-invoices (links made up).
    private const string Invoices = """
        {"invoices":[
          {"url":"https://invoice.stripe.com/i/acct_TEST123/live_SECRET1?s=ap","date":"2026-12-14T00:03:38.000Z","paid":5},
          {"url":"https://invoice.stripe.com/i/acct_TEST123/live_SECRET2?s=ap","date":"2026-11-14T00:00:38.000Z","paid":12.5},
          {"url":"","date":"2026-10-14T00:01:11.000Z","paid":5},
          {"url":"https://invoice.stripe.com/i/acct_TEST123/live_SECRET4?s=ap","date":"not a date","paid":5}
        ]}
        """;

    [Fact]
    public void Reads_the_billing_history()
    {
        var invoices = GhostCrawler.ParseInvoices(JsonNode.Parse(Invoices)!);

        Assert.Equal(2, invoices.Count);
        Assert.Equal("20261214T000338Z", invoices[0].Id);
        Assert.Equal(new DateTimeOffset(2026, 12, 14, 0, 3, 38, TimeSpan.Zero), invoices[0].Date);
        Assert.Equal(5m, invoices[0].Amount);
        Assert.Equal("https://invoice.stripe.com/i/acct_TEST123/live_SECRET1?s=ap", invoices[0].HostedUrl);
        Assert.Equal(12.5m, invoices[1].Amount);
    }

    [Fact]
    public void An_answer_without_invoices_gives_none() =>
        Assert.Empty(GhostCrawler.ParseInvoices(JsonNode.Parse("{}")!));

    [Fact]
    public void Reads_the_billing_user_id()
    {
        Assert.Equal("210", GhostCrawler.ParseUserId(JsonNode.Parse("""{"user":{"id":210,"email_address":"a@b.c"}}""")!));
        Assert.Equal("abc", GhostCrawler.ParseUserId(JsonNode.Parse("""{"user":{"id":"abc"}}""")!));
        Assert.Null(GhostCrawler.ParseUserId(JsonNode.Parse("""{"user":{}}""")!));
    }

    [Fact]
    public void Builds_the_pdf_lookup_from_the_hosted_invoice_link()
    {
        var url = GhostCrawler.PdfFileUrl("https://invoice.stripe.com/i/acct_TEST123/live_SECRET1?s=ap");
        Assert.Equal("https://invoicedata.stripe.com/invoice_pdf_file_url/acct_TEST123?secret=live_SECRET1", url?.ToString());
    }

    [Theory]
    [InlineData("https://example.com/i/acct_TEST123/live_SECRET1")]
    [InlineData("https://invoice.stripe.com/i/acct_TEST123")]
    [InlineData("not a url")]
    public void Ignores_links_that_are_no_stripe_invoice(string link) =>
        Assert.Null(GhostCrawler.PdfFileUrl(link));

    [Theory]
    [InlineData("attachment; filename=\"Invoice-A8C7D18-0118.pdf\"; filename*=UTF-8''Invoice-A8C7D18-0118.pdf", "Invoice-A8C7D18-0118.pdf")]
    [InlineData("attachment; filename=Invoice-1.pdf", "Invoice-1.pdf")]
    [InlineData("attachment; filename=\"../../evil.pdf\"", "evil.pdf")]
    [InlineData("attachment; filename=\"page.html\"", null)]
    [InlineData("inline", null)]
    [InlineData(null, null)]
    public void Takes_the_file_name_from_the_download(string? header, string? expected) =>
        Assert.Equal(expected, GhostCrawler.FileNameFrom(header));

    [Fact]
    public void Recognises_the_sign_in_code_request()
    {
        var error = GhostCrawler.ParseError("""
            {"errors":[{"message":"User must verify session to login.","context":"A 6-digit sign-in verification code has been sent to your email to keep your account safe.","type":"Needs2FAError","details":null}]}
            """);

        Assert.Equal("Needs2FAError", error?.Type);
        Assert.StartsWith("A 6-digit", error?.Context);
    }

    [Theory]
    [InlineData("OK")]
    [InlineData("{}")]
    [InlineData("")]
    public void An_answer_without_errors_is_no_error(string body) =>
        Assert.Null(GhostCrawler.ParseError(body));
}

public class GhostSignInCodeTests
{
    private static MailSummary Mail(string sender, string subject, string? preview = null) =>
        new("id", null, sender, subject, preview, DateTimeOffset.UtcNow, false);

    [Fact]
    public void Reads_the_code_from_the_subject() =>
        Assert.Equal("770718", GhostCrawler.SignInCodeFrom(Mail("der-albert-com-sein-blog@ghost.io", "770718 is your Ghost sign in verification code")));

    [Fact]
    public void Reads_the_code_from_the_preview_when_the_subject_has_none() =>
        Assert.Equal("123456", GhostCrawler.SignInCodeFrom(Mail("blog@ghost.io", "Sign in", "Anmeldebestätigung Bitte gib deinen Bestätigungscode ein: 123456 Gerät Chrome")));

    [Theory]
    [InlineData("someone@example.com", "770718 is your Ghost sign in verification code")]
    [InlineData("blog@ghost.io", "New comment on post 123456")]
    [InlineData("blog@ghost.io", "1234567 is your Ghost sign in verification code")]
    public void Ignores_other_mails(string sender, string subject) =>
        Assert.Null(GhostCrawler.SignInCodeFrom(Mail(sender, subject)));
}

public class MailedCodeReaderTests
{
    private sealed class FakeMailbox(Func<int, IReadOnlyList<MailSummary>> mailsOnCall) : IMailboxClient
    {
        public int Calls { get; private set; }

        public async IAsyncEnumerable<MailSummary> ListMessagesAsync(DateTimeOffset since, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            var mails = mailsOnCall(++Calls);
            foreach (var mail in mails.Where(m => m.ReceivedAt >= since))
                yield return mail;
            await Task.CompletedTask;
        }

        public Task<IReadOnlyList<MailAttachmentInfo>> ListAttachmentsAsync(string messageId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<byte[]> DownloadAttachmentAsync(string messageId, string attachmentId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string?> GetBodyAsync(string messageId, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private static readonly DateTimeOffset Requested = DateTimeOffset.UtcNow;

    private static MailSummary Code(string code, DateTimeOffset received, bool sent = false) =>
        new(code, null, "blog@ghost.io", $"{code} is your Ghost sign in verification code", null, received, false, SentByMailbox: sent);

    private static MailedCodeReader Reader(IMailboxClient mailbox) =>
        new(mailbox, Microsoft.Extensions.Logging.Abstractions.NullLogger<MailedCodeReader>.Instance) { PollInterval = TimeSpan.FromMilliseconds(10) };

    [Fact]
    public async Task Waits_for_the_mail_and_takes_the_newest_code()
    {
        var mailbox = new FakeMailbox(call => call < 3
            ? [Code("111111", Requested.AddMinutes(-10))]
            : [Code("111111", Requested.AddMinutes(-10)), Code("222222", Requested.AddSeconds(5)), Code("333333", Requested.AddSeconds(20))]);

        var code = await Reader(mailbox).WaitForCodeAsync(GhostCrawler.SignInCodeFrom, Requested, TimeSpan.FromSeconds(5), CancellationToken.None);

        Assert.Equal("333333", code);
        Assert.Equal(3, mailbox.Calls);
    }

    [Fact]
    public async Task Ignores_old_and_own_mails_and_gives_up_after_the_timeout()
    {
        var mailbox = new FakeMailbox(_ => [Code("111111", Requested.AddMinutes(-10)), Code("222222", Requested.AddSeconds(5), sent: true)]);

        var code = await Reader(mailbox).WaitForCodeAsync(GhostCrawler.SignInCodeFrom, Requested, TimeSpan.FromMilliseconds(100), CancellationToken.None);

        Assert.Null(code);
    }

    [Fact]
    public async Task Gives_up_at_once_when_the_mailbox_cannot_be_read()
    {
        var mailbox = new FakeMailbox(_ => throw new MailNotSignedInException());

        var code = await Reader(mailbox).WaitForCodeAsync(GhostCrawler.SignInCodeFrom, Requested, TimeSpan.FromMinutes(5), CancellationToken.None);

        Assert.Null(code);
        Assert.Equal(1, mailbox.Calls);
    }
}
