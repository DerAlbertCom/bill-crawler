using BillCrawler.Core.Shared.Storage;

namespace BillCrawler.Tests.Core;

public class NotificationMailMatcherTests
{
    private static readonly DateTimeOffset InvoiceDate = new(2026, 12, 15, 0, 0, 0, TimeSpan.Zero);

    private static CollectedDocument Mail(string id, string sender, DateTimeOffset received, string file = "message.mail.html", string? origin = null) =>
        new($"{id}/{file}", $"/tmp/{id}/{file}", file, "text/html", DocumentKind.MailBody,
            new SourceInfo("mail", id, sender, "Deine congstar Rechnung", received), origin);

    [Fact]
    public void Picks_the_vendor_mail_closest_to_the_invoice_date()
    {
        var docs = new[]
        {
            Mail("late", "noreply@info.congstar.de", InvoiceDate.AddDays(5)),
            Mail("same-day", "noreply@info.congstar.de", InvoiceDate.AddHours(7)),
            Mail("other-vendor", "billing@vodafone.de", InvoiceDate.AddHours(1)),
        };

        (NotificationMailMatcher.Find(docs, "congstar.de", InvoiceDate, "portal:congstar:")?.SourceId).Should().Be("same-day");
    }

    [Fact]
    public void Ignores_mails_outside_the_window()
    {
        var docs = new[]
        {
            Mail("too-early", "kundenservice@congstar.de", InvoiceDate.AddDays(-2)),
            Mail("too-late", "kundenservice@congstar.de", InvoiceDate.AddDays(8)),
        };

        NotificationMailMatcher.Find(docs, "congstar.de", InvoiceDate, "portal:congstar:").Should().BeNull();
    }

    [Fact]
    public void Skips_a_mail_that_already_holds_another_portal_invoice()
    {
        var docs = new[]
        {
            Mail("taken", "noreply@info.congstar.de", InvoiceDate),
            Mail("taken", "noreply@info.congstar.de", InvoiceDate, "rechnung.pdf", "portal:congstar:111"),
            Mail("free", "noreply@info.congstar.de", InvoiceDate.AddDays(1)),
        };

        (NotificationMailMatcher.Find(docs, "congstar.de", InvoiceDate, "portal:congstar:")?.SourceId).Should().Be("free");
    }

    [Fact]
    public void Lists_vendor_mails_that_have_no_invoice_file()
    {
        var docs = new[]
        {
            Mail("waiting", "noreply@info.congstar.de", InvoiceDate),
            Mail("done", "noreply@info.congstar.de", InvoiceDate.AddDays(-30)),
            Mail("done", "noreply@info.congstar.de", InvoiceDate.AddDays(-30), "rechnung.pdf", "portal:congstar:1") with { Kind = DocumentKind.Pdf },
            Mail("older-waiting", "kundenservice@congstar.de", InvoiceDate.AddDays(-60)),
            Mail("other-vendor", "billing@vodafone.de", InvoiceDate),
        };

        var waiting = NotificationMailMatcher.MailsWithoutInvoiceFile(docs, "congstar.de");

        waiting.Select(s => s.SourceId).Should().Equal("older-waiting", "waiting");
    }

    [Theory]
    [InlineData("noreply@info.congstar.de", true)]
    [InlineData("kundenservice@congstar.de", true)]
    [InlineData("x@notcongstar.de", false)]
    [InlineData("congstar.de", false)]
    [InlineData(null, false)]
    public void Sender_domain_includes_subdomains(string? sender, bool expected) =>
        NotificationMailMatcher.IsFromDomain(sender, "congstar.de").Should().Be(expected);
}
