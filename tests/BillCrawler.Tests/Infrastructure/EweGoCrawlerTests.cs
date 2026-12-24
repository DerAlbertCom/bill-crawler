using System.Text.Json.Nodes;
using BillCrawler.Core.Shared.Storage;
using BillCrawler.Infrastructure.Portals.EweGo;

namespace BillCrawler.Tests.Infrastructure;

public class EweGoCrawlerTests
{
    // Shape of the GraphQL answer to getContractInvoicesPaginated (ids made up).
    private const string Invoices = """
        {"data":{"contract":{"invoices":{"edges":[
          {"cursor":"inv-1","node":{"id":"inv-1","billingPeriodStart":"2026-06-01","billingPeriodEnd":"2026-06-30","__typename":"ChargeInvoice",
            "documents":{"invoicePdf":{"id":"doc-1","name":"invoice-inv-1.pdf"},"cdrPdf":null,"cdrCsv":{"id":"CDR_CSV_inv-1","name":"cdr-inv-1.csv"}}}},
          {"cursor":"inv-2","node":{"id":"inv-2","billingPeriodStart":"2026-05-01","billingPeriodEnd":"2026-05-31","__typename":"ChargeInvoice",
            "documents":{"invoicePdf":null,"cdrPdf":null,"cdrCsv":null}}},
          {"cursor":"card-1","node":{"id":"card-1","shippingDate":"2023-04-20","__typename":"RfidCardInvoice",
            "documents":{"rfidCardInvoicePdf":{"id":"doc-card","name":"card.pdf"}}}}
        ],"pageInfo":{"hasNextPage":true,"endCursor":"card-1"}}}}}
        """;

    [Fact]
    public void Reads_the_invoices_with_a_pdf()
    {
        var (invoices, next) = EweGoCrawler.ParseInvoices(JsonNode.Parse(Invoices)!);

        invoices.Count.Should().Be(2);
        invoices[0].Id.Should().Be("inv-1");
        invoices[0].DocumentId.Should().Be("doc-1");
        invoices[0].Month.Should().Be(new DateOnly(2026, 6, 1));
        invoices[0].Date.Should().Be(new DateTimeOffset(2026, 6, 30, 0, 0, 0, TimeSpan.Zero));
        invoices[0].FileName.Should().Be("EWE-Go_Rechnung_2026-06.pdf");
        invoices[1].DocumentId.Should().Be("doc-card");
        invoices[1].Month.Should().BeNull();
        next.Should().Be("card-1");
    }

    [Fact]
    public void The_last_page_has_no_next_cursor()
    {
        var (_, next) = EweGoCrawler.ParseInvoices(JsonNode.Parse("""{"data":{"contract":{"invoices":{"edges":[],"pageInfo":{"hasNextPage":false,"endCursor":null}}}}}""")!);
        next.Should().BeNull();
    }

    [Fact]
    public void Takes_only_billing_contracts()
    {
        var json = JsonNode.Parse("""{"data":{"customer":{"contracts":[{"id":"charging","isBillingContract":false},{"id":"billing","isBillingContract":true}]}}}""")!;
        EweGoCrawler.ParseBillingContracts(json).Should().Equal("billing");
    }

    [Fact]
    public void Files_the_invoice_under_the_mail_of_its_month()
    {
        var invoice = new EweGoCrawler.EweGoInvoice("inv-4", "doc-4", new DateOnly(2026, 4, 1), new DateTimeOffset(2026, 4, 30, 0, 0, 0, TimeSpan.Zero), "x.pdf");
        CollectedDocument Mail(string id, string subject, DateTimeOffset received, string? origin = null) => new(
            id, $"/tmp/{id}", "message.mail.html", "text/html", DocumentKind.MailBody,
            new SourceInfo("mail", id, "noreply@ewe-go.de", subject, received), origin);

        var mails = new[]
        {
            Mail("march", "Ihre EWE Go Ladetarif-Rechnung \"März, 2026\"", new(2026, 4, 3, 0, 0, 0, TimeSpan.Zero)),
            Mail("april", "Ihre EWE Go Ladetarif-Rechnung \"April, 2026\"", new(2026, 5, 8, 0, 0, 0, TimeSpan.Zero)),
        };

        (EweGoCrawler.FindMail(mails, invoice)?.SourceId).Should().Be("april");
        EweGoCrawler.FindMail([mails[1] with { Origin = "portal:ewe-go:other" }], invoice).Should().BeNull();
        EweGoCrawler.FindMail(mails, invoice with { Month = null }).Should().BeNull();
    }

    [Fact]
    public void Month_label_is_german() => EweGoCrawler.MonthLabel(new DateOnly(2026, 3, 1)).Should().Be("März, 2026");
}
