using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using BillCrawler.Core.Shared.Storage;
using BillCrawler.Infrastructure.Portals;
using BillCrawler.Infrastructure.Portals.Tesla;

namespace BillCrawler.Tests.Infrastructure;

public class TeslaCrawlerTests
{
    // Shape of /teslaaccount/ownership/oxp-bff-api/documents (ids made up).
    private const string Documents = """
        {"code":200,"data":{"documentList":[{"contentId":"c-1","name":"Final Invoice","type":"FINAL_INVOICE"}],
         "fsdSubscriptionInvoice":[],
         "premiumConnectivityInvoice":[
           {"invoiceDate":"2026-11-17T12:57:07","invoiceId":"inv-nov","invoiceName":"EINVOICING"},
           {"invoiceDate":"2026-12-17T12:57:14","invoiceId":"inv-dec","invoiceName":"EINVOICING"},
           {"invoiceDate":null,"invoiceId":"broken","invoiceName":"EINVOICING"}],
         "roadsideAssistanceInvoice":[],"upgradesInvoiceList":[]},"message":"success","success":true}
        """;

    [Fact]
    public void Reads_the_subscription_invoices_newest_first()
    {
        var invoices = TeslaCrawler.ParseInvoices(JsonNode.Parse(Documents)!);

        invoices.Select(i => i.Id).Should().Equal("inv-dec", "inv-nov");
        invoices[0].Date.Should().Be(new DateTimeOffset(2026, 12, 17, 12, 57, 14, TimeSpan.FromHours(1)));
    }

    [Fact]
    public void Takes_the_reservation_number_of_each_car()
    {
        var json = JsonNode.Parse("""{"data":{"vehicleList":[{"vin":"V1","rn":"RN1"},{"vin":"V2","rn":"RN2"},{"vin":"V3"}]}}""")!;
        TeslaCrawler.ParseReservationNumbers(json).Should().Equal("RN1", "RN2");
    }

    [Theory]
    [InlineData("inline;filename=4020D0006560350_DE-DE.pdf", "4020D0006560350_DE-DE.pdf")]
    [InlineData("attachment; filename=\"a.pdf\"", "a.pdf")]
    [InlineData(null, null)]
    public void Reads_the_file_name(string? disposition, string? expected) =>
        TeslaCrawler.FileNameFrom(disposition).Should().Be(expected);

    [Fact]
    public void Finds_the_download_button_of_the_export_mail()
    {
        const string html = """
            <p>Ihre angeforderter Ladehistorie wurde in einer ZIP-Datei zusammengefasst.</p>
            <a href="https://link.tesla.com/ls/click?upn=u001.download&amp;x=1" class="cta"><span>Herunterladen</span></a>
            <a href="https://link.tesla.com/ls/click?upn=u001.privacy">Datenschutz u. Rechtsgrundlagen</a>
            """;
        (TeslaCrawler.FindDownloadLink(html)?.ToString()).Should().Be("https://link.tesla.com/ls/click?upn=u001.download&x=1");
        TeslaCrawler.FindDownloadLink("<a href=\"https://x\">Datenschutz</a>").Should().BeNull();
    }

    [Fact]
    public void Reads_the_document_id_of_the_charging_page() =>
        TeslaCrawler.DocumentIdFrom(new Uri(
            "https://www.tesla.com/teslaaccount/invoices/charging/9d29ede2-7f7e-4165-9482-fb326bb5a880?redirect=no&utm_campaign=supercharger_receipts")).Should().Be("9d29ede2-7f7e-4165-9482-fb326bb5a880");

    [Fact]
    public void Recognises_the_export_mail()
    {
        SourceInfo Mail(string subject) => new("mail", "m", "noreply@tesla.com", subject, DateTimeOffset.UtcNow);
        TeslaCrawler.IsChargingExportMail(Mail("Ihre Ladegebühr-Abrechnungen sind abrufbereit")).Should().BeTrue();
        TeslaCrawler.IsChargingExportMail(Mail("Ihr Tesla Assisted Driving-Abonnement ist bestätigt")).Should().BeFalse();
        TeslaCrawler.IsChargingExportMail(new SourceInfo("mail", "m", "x@other.com", "Ihre Ladegebühr-Abrechnungen sind abrufbereit", null)).Should().BeFalse();
    }

    [Fact]
    public void Reads_the_invoice_date_from_the_pdf_text()
    {
        var text = "Rechnungsnummer 4031P0018643657 Rechnungsdatum 2026/05/29 Referenznummer e00f";
        TeslaCrawler.InvoiceDateFromText(text).Should().Be(new DateTimeOffset(2026, 5, 29, 0, 0, 0, TimeSpan.FromHours(2)));
        TeslaCrawler.InvoiceDateFromText("Invoice Date2026/01/03").Should().Be(new DateTimeOffset(2026, 1, 3, 0, 0, 0, TimeSpan.FromHours(1)));
        TeslaCrawler.InvoiceDateFromText("no date here").Should().BeNull();
    }

    [Fact]
    public void Each_pdf_of_the_export_is_one_invoice_named_by_its_session()
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (folder, name) in new[] { ("session-a", "4031P1_DE-DE.pdf"), ("session-b", "4010P2_DE-DE.pdf") })
            {
                using var writer = archive.CreateEntry($"{folder}/{name}").Open();
                writer.Write(Encoding.ASCII.GetBytes("%PDF-1.4 not a real pdf"));
            }
            archive.CreateEntry("readme.txt");
        }

        var invoices = TeslaCrawler.ReadChargingZip(buffer.ToArray());

        invoices.Select(i => i.SessionId).Should().Equal("session-a", "session-b");
        invoices[0].FileName.Should().Be("4031P1_DE-DE.pdf");
        invoices[0].Date.Should().BeNull(); // unreadable PDF: the crawler falls back to the mail date
        Encoding.ASCII.GetString(invoices[0].Content).Should().StartWith("%PDF");
    }

    [Fact]
    public void Reads_the_shop_orders()
    {
        var json = JsonNode.Parse("""
            {"orders":[{"orderNumber":"WAAA","status":"DELIVERED","createdAt":"2026-01-25T14:40:22Z"},{"orderNumber":"WBBB","createdAt":null}],
             "pagination":{"current":1,"pages":2}}
            """)!;
        TeslaCrawler.ParseShopOrders(json).Should().Equal(
            new TeslaCrawler.ShopOrder("WAAA", new DateTimeOffset(2026, 1, 25, 14, 40, 22, TimeSpan.Zero)));
        TeslaCrawler.ParseShopOrders(JsonNode.Parse("{}")!).Should().BeEmpty();
    }

    [Fact]
    public void Reads_the_invoice_ids_of_a_shop_order()
    {
        TeslaCrawler.ParseShopInvoiceIds(JsonNode.Parse("""{"invoiceData":[{"parts":["1"],"dms_ref_id":"i-1"},{"parts":["2"]}]}""")!).Should().Equal("i-1");
        TeslaCrawler.ParseShopInvoiceIds(JsonNode.Parse("""{"invoiceData":null}""")!).Should().BeEmpty();
    }

    [Fact]
    public void Only_a_signed_in_shop_session_has_an_address()
    {
        TeslaCrawler.ShopEmail(JsonNode.Parse("""{"authenticated":true,"profile":{"emailId":"a@example.com"}}""")!).Should().Be("a@example.com");
        TeslaCrawler.ShopEmail(JsonNode.Parse("""{"authenticated":false}""")!).Should().BeNull();
    }

    [Theory]
    [InlineData("161.0.7710.4", "Chrome/161.0.0.0 Safari/537.36")]
    public void The_user_agent_is_a_desktop_chrome(string version, string end)
    {
        var agent = PlaywrightPortalRunner.UserAgent(version);
        agent.Should().EndWith(end);
        agent.Should().NotContain("Headless");
    }
}
