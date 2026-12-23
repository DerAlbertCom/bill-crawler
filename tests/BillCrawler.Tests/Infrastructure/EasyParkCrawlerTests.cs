using BillCrawler.Infrastructure.Portals.EasyPark;

namespace BillCrawler.Tests.Infrastructure;

public class EasyParkCrawlerTests
{
    [Fact]
    public void Finds_the_receipt_link_in_an_EasyPark_mail()
    {
        const string html = """
            <a href="https://epic-api.easyparksystem.net/rest/resources/billinginfos/1882204062/43cfb30a-6240-4ae4-b596-63a0fc323378/receipt.pdf" target="_blank">Beleg herunterladen</a>
            <a href="https://legals.easyparksystem.net/DE/tc/de/terms_de_de.pdf">Allgemeine Geschäftsbedingungen</a>
            """;

        var link = EasyParkCrawler.FindReceiptLink(html);

        Assert.NotNull(link);
        Assert.Equal("1882204062", link.InvoiceId);
        Assert.Equal("https://epic-api.easyparksystem.net/rest/resources/billinginfos/1882204062/43cfb30a-6240-4ae4-b596-63a0fc323378/receipt.pdf", link.Url.ToString());
    }

    [Fact]
    public void A_mail_without_receipt_link_gives_none() =>
        Assert.Null(EasyParkCrawler.FindReceiptLink("""<a href="https://legals.easyparksystem.net/DE/tc/de/terms_de_de.pdf">AGB</a>"""));
}
