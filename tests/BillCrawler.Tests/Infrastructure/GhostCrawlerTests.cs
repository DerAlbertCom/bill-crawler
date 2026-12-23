using System.Text.Json.Nodes;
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
