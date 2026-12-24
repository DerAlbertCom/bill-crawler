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

        link.Should().NotBeNull();
        link.InvoiceId.Should().Be("1882204062");
        link.Url.ToString().Should().Be("https://epic-api.easyparksystem.net/rest/resources/billinginfos/1882204062/43cfb30a-6240-4ae4-b596-63a0fc323378/receipt.pdf");
    }

    [Fact]
    public void A_mail_without_receipt_link_gives_none() =>
        EasyParkCrawler.FindReceiptLink("""<a href="https://legals.easyparksystem.net/DE/tc/de/terms_de_de.pdf">AGB</a>""").Should().BeNull();
}
