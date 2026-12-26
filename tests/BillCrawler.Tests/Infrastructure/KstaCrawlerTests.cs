using System.Text.Json.Nodes;
using AwesomeAssertions;
using BillCrawler.Infrastructure.Portals.Ksta;

namespace BillCrawler.Tests.Infrastructure;

public class KstaCrawlerTests
{
    // Shape of /api/plenigo/customer/invoices (ids made up).
    private const string Page = """
        {"startingAfterId":5002,"items":[
          {"invoiceId":5001,"invoiceDate":"2026-12-11T02:15:52.134305Z","type":"INVOICE","status":"PAID","accumulatedPrice":4.9},
          {"invoiceId":5002,"invoiceDate":"2026-06-10T22:30:00Z","type":"INVOICE","status":"PAID","accumulatedPrice":4.9},
          {"invoiceId":5003,"invoiceDate":null}]}
        """;

    [Fact]
    public void Reads_id_and_german_day_of_each_invoice()
    {
        var (invoices, next) = KstaCrawler.ParseInvoices(JsonNode.Parse(Page));

        invoices.Should().Equal(
            new KstaCrawler.KstaInvoice("5001", new DateTimeOffset(2026, 12, 11, 12, 0, 0, TimeSpan.FromHours(1))),
            new KstaCrawler.KstaInvoice("5002", new DateTimeOffset(2026, 6, 11, 12, 0, 0, TimeSpan.FromHours(2))));
        next.Should().Be("5002");
    }

    [Theory]
    [InlineData("""{"items":[]}""")]
    [InlineData("""{"startingAfterId":null,"items":[]}""")]
    [InlineData("""{"startingAfterId":0}""")]
    public void The_last_page_has_no_next(string json) => KstaCrawler.ParseInvoices(JsonNode.Parse(json)).Next.Should().BeNull();

    [Theory]
    [InlineData("7", 1, 7)]
    [InlineData("3600", 1, 60)]
    [InlineData(null, 1, 5)]
    [InlineData("soon", 3, 20)]
    public void Waits_as_long_as_the_api_asks(string? retryAfter, int attempt, int seconds) =>
        KstaCrawler.RetryDelay(retryAfter, attempt).Should().Be(TimeSpan.FromSeconds(seconds));

    [Fact]
    public void Decodes_the_base64_pdf()
    {
        var pdf = "%PDF-1.6 test"u8.ToArray();
        KstaCrawler.DecodePdf(Convert.ToBase64String(pdf) + "\n").Should().Equal(pdf);
        KstaCrawler.DecodePdf(Convert.ToBase64String("<html>"u8)).Should().BeNull();
        KstaCrawler.DecodePdf("<html>login</html>").Should().BeNull();
    }
}
