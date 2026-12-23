using BillCrawler.Infrastructure.Portals.Congstar;

namespace BillCrawler.Tests.Infrastructure;

public class CongstarCrawlerTests
{
    // Shape of GET /customer-bills-api/v2/bills?type=monthly (values made up).
    private const string Bills = """
        {"bills":[
          {"id":"2FRabc","month":"November 2026","number":"7600000001","dateIssued":"15.12.2026","amount":23.0,"type":"MONTHLY","link":"/v2/pdf/2FRabc"},
          {"id":"2FMxyz-_","month":"April 2026","number":"7600000002","dateIssued":"15.05.2026","amount":34.12,"type":"MONTHLY","link":"/v2/pdf/2FMxyz-_"}
        ]}
        """;

    [Fact]
    public void Reads_the_bill_list()
    {
        var bills = CongstarCrawler.ParseBills(Bills);

        Assert.Equal(2, bills.Count);
        Assert.Equal("2FRabc", bills[0].Id);
        Assert.Equal("7600000001", bills[0].Number);
        Assert.Equal(23.0m, bills[0].Amount);
        Assert.Equal(new DateTimeOffset(2026, 12, 15, 0, 0, 0, TimeSpan.Zero), bills[0].IssuedAt);
        Assert.Equal(new DateTimeOffset(2026, 5, 15, 0, 0, 0, TimeSpan.Zero), bills[1].IssuedAt);
    }

    [Fact]
    public void An_empty_list_is_empty() => Assert.Empty(CongstarCrawler.ParseBills("""{"bills":[]}"""));

    [Theory]
    [InlineData("""inline; filename="congstar_1_2026_11_Monatsrechnung_7600000001.pdf.pdf" """, "congstar_1_2026_11_Monatsrechnung_7600000001.pdf")]
    [InlineData("attachment; filename=rechnung.pdf", "rechnung.pdf")]
    [InlineData("inline", null)]
    [InlineData(null, null)]
    public void Takes_the_file_name_from_content_disposition(string? header, string? expected)
    {
        Assert.Equal(expected, CongstarCrawler.FileNameFrom(header));
    }
}
