using BillCrawler.Infrastructure.Portals.Paddle;

namespace BillCrawler.Tests.Infrastructure;

public class PaddleCrawlerTests
{
    [Fact]
    public void Finds_the_invoice_link_in_a_Paddle_mail()
    {
        const string html = """
            <a href="https://my.paddle.com/receipt/15630180-143915873/59865856-chre3b948c841e8-d08aecd125?a=1&amp;b=2">View Invoice</a>
            <a href="https://subscription-management.paddle.com/subscription/3750211/hash/abc/manage-subscription">review</a>
            """;

        var link = PaddleCrawler.FindInvoiceLink(html);

        Assert.NotNull(link);
        Assert.Equal("15630180-143915873", link.InvoiceId);
        Assert.Equal("https://my.paddle.com/receipt/15630180-143915873/59865856-chre3b948c841e8-d08aecd125", link.Url.ToString());
    }

    [Fact]
    public void A_mail_without_invoice_link_gives_none() =>
        Assert.Null(PaddleCrawler.FindInvoiceLink("""<a href="https://paddle.net?h=ffea">paddle.net</a>"""));
}
