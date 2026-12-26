using AwesomeAssertions;
using BillCrawler.Infrastructure.Portals.Spiegel;

namespace BillCrawler.Tests.Infrastructure;

public class SpiegelCrawlerTests
{
    private static readonly Uri InvoicesPage = new("https://gruppenkonto.spiegel.de/meinkonto/abonnements/rechnungen2.html?dnt_uSubId=P-1");

    [Fact]
    public void Finds_the_invoice_page_of_each_subscription()
    {
        const string html = """
            <a href="/meinkonto/abonnements/adressen.html">Adressen</a>
            <a href="/meinkonto/abonnements/rechnungen2.html?dnt_uSubId=P-1">Rechnungen</a>
            <a href="/meinkonto/abonnements/kuendigungzuruecknehmen.html?dnt_uSubId=P-1">Kündigung zurücknehmen</a>
            <a href="/meinkonto/abonnements/rechnungen2.html?dnt_uSubId=P-2">Rechnungen</a>
            <a href="https://example.com/abonnements/rechnungen2.html">Rechnungen</a>
            """;
        SpiegelCrawler.ParseSubscriptionLinks(html).Select(u => u.PathAndQuery).Should().Equal(
            "/meinkonto/abonnements/rechnungen2.html?dnt_uSubId=P-1",
            "/meinkonto/abonnements/rechnungen2.html?dnt_uSubId=P-2");
    }

    [Fact]
    public void Reads_the_invoice_table()
    {
        const string html = """
            <table class="cms-table"><tbody>
            <tr><th>Datum</th><th>Rechnungsnummer</th><th>Beschreibung</th><th>Preis</th><th>PDF-Download</th></tr>
            <tr><td>24.12.2026</td><td> 1002 </td><td>SPIEGEL+</td><td>25.96&nbsp;€</td>
              <td><a href="/meinkonto/abonnements/rechnungen2.html?dnt_uSubId=P-1&amp;dnt_downloadInvoiceId=1002">herunterladen</a></td></tr>
            <tr><td>26.11.2026</td><td>1001</td><td>SPIEGEL+</td><td>14.36&nbsp;€</td><td></td></tr>
            </tbody></table>
            """;
        SpiegelCrawler.ParseInvoices(html, InvoicesPage).Should().Equal(new SpiegelCrawler.SpiegelInvoice("1002", new DateOnly(2026, 12, 24),
            new Uri("https://gruppenkonto.spiegel.de/meinkonto/abonnements/rechnungen2.html?dnt_uSubId=P-1&dnt_downloadInvoiceId=1002")));
    }
}
