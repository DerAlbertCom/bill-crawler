using System.Text.Json.Nodes;
using AwesomeAssertions;
using BillCrawler.Infrastructure.Portals.Microsoft365;

namespace BillCrawler.Tests.Infrastructure;

public class Microsoft365CrawlerTests
{
    private const string Account = "/providers/Microsoft.Billing/billingAccounts/a:b_2019-05-31";

    [Fact]
    public void Takes_only_active_customer_agreement_accounts()
    {
        var json = JsonNode.Parse($$$"""
            {"value":[
              {"id":"{{{Account}}}","properties":{"agreementType":"MicrosoftCustomerAgreement","accountStatus":"Active"}},
              {"id":"/providers/Microsoft.Billing/billingAccounts/off","properties":{"agreementType":"MicrosoftCustomerAgreement","accountStatus":"Disabled"}},
              {"id":"/providers/Microsoft.Billing/billingAccounts/old","properties":{"agreementType":"MicrosoftOnlineServicesProgram","accountStatus":"Active"}}]}
            """)!;
        Microsoft365Crawler.ParseAccounts(json).Should().Equal(Account);
    }

    private static JsonNode Invoice(string status, string type = "Invoice", string extra = "") => JsonNode.Parse($$$"""
        {"id":"{{{Account}}}/invoices/G1","name":"G1","properties":{"invoiceDate":"2026-11-23T01:11:52.1274582Z","status":"{{{status}}}",
         "documentType":"{{{type}}}","documents":[{"kind":"Invoice","name":"doc1"}]{{{extra}}}}}
        """)!;

    [Fact]
    public void Reads_an_invoice()
    {
        var invoice = Microsoft365Crawler.ParseInvoice(Invoice("Paid"))!;
        invoice.Should().Be(new Microsoft365Crawler.Invoice($"{Account}/invoices/G1", "G1",
            new DateTimeOffset(2026, 11, 23, 1, 11, 52, TimeSpan.Zero).AddTicks(1274582), "doc1"));
        invoice.FileName.Should().Be("Microsoft_G1.pdf");
    }

    [Fact]
    public void Marks_void_invoices_and_credit_notes_in_the_file_name()
    {
        Microsoft365Crawler.ParseInvoice(Invoice("Void"))!.FileName.Should().Be("Microsoft_G1_Void.pdf");
        Microsoft365Crawler.ParseInvoice(Invoice("Paid", "CreditNote"))!.FileName.Should().Be("Microsoft_G1_CreditNote.pdf");
    }

    [Fact]
    public void A_corrected_invoice_names_its_credit_note()
    {
        var invoice = Microsoft365Crawler.ParseInvoice(Invoice("Paid", extra: $$$""","rebillDetails":{"creditNoteDocumentId":"{{{Account}}}/invoices/G2"}"""));
        invoice!.CreditNoteId.Should().Be($"{Account}/invoices/G2");
    }

    [Fact]
    public void Skips_an_invoice_without_a_document() =>
        Microsoft365Crawler.ParseInvoice(JsonNode.Parse($$$"""{"id":"{{{Account}}}/invoices/G1","name":"G1","properties":{"invoiceDate":"2026-11-23T01:11:52Z"}}""")).Should().BeNull();

    [Theory]
    [InlineData("""{"url":"https://x.blob.core.windows.net/a.pdf?sig=1"}""", "https://x.blob.core.windows.net/a.pdf?sig=1")]
    [InlineData("""{"properties":{"url":"https://x.blob.core.windows.net/b.pdf"}}""", "https://x.blob.core.windows.net/b.pdf")]
    [InlineData("""{"url":"http://x/a.pdf"}""", null)]
    [InlineData("{}", null)]
    [InlineData("", null)]
    public void Reads_the_pdf_link(string json, string? expected) => Microsoft365Crawler.PdfLink(json)?.ToString().Should().Be(expected);
}
