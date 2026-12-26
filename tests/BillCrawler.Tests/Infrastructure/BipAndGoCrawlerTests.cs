using AwesomeAssertions;
using BillCrawler.Infrastructure.Portals.BipAndGo;

namespace BillCrawler.Tests.Infrastructure;

public class BipAndGoCrawlerTests
{
    private static string Row(string number, string date, string amountCell, string included = "") => $"""
        <div class="table__row">
          <div class="table__column table__column--strong"><div class="table__header">Facture n°</div><div class="table__data table__data--strong">{number}</div></div>
          <div class="table__column"><div class="table__header">Date de facture</div><div class="table__data">{date}</div></div>
          <div class="table__column"><div class="table__header">Date d'échéance du paiement</div><div class="table__data">17/02/2026</div></div>
          <div class="table__column"><div class="table__data"><div><div class="table__data table__data--btndl"><p><strong>10,00€</strong></p>{amountCell}</div></div></div></div>
          <div class="table__column table__column--full"><div class="table__data">{included}</div></div>
        </div>
        """;

    private static string Link(string id) => $"""<a class="table__data--icon" href="accounting_module/{id}/SaleInvoiceTransaction_downloadPDF"></a>""";

    // Shape of /mon_compte/factures/ (numbers made up).
    private static string Page(params string[] rows) =>
        $"""<div class="table table--col6"><div class="table__header_row"><div class="table__header_column">Facture n°</div></div>{string.Concat(rows)}</div>""";

    [Fact]
    public void Reads_number_date_and_pdf_of_each_invoice() =>
        BipAndGoCrawler.ParseInvoices(Page(Row("SI2601-1", "06/02/2026", Link("20260206.1-A")), Row("SI2411-2", "06/12/2024", Link("20241206.2-B"))))
            .Should().Equal(
                new BipAndGoCrawler.BipAndGoInvoice("SI2601-1", new DateOnly(2026, 2, 6),
                    new Uri("https://account.bipandgo.com/mon_compte/factures/accounting_module/20260206.1-A/SaleInvoiceTransaction_downloadPDF")),
                new BipAndGoCrawler.BipAndGoInvoice("SI2411-2", new DateOnly(2024, 12, 6),
                    new Uri("https://account.bipandgo.com/mon_compte/factures/accounting_module/20241206.2-B/SaleInvoiceTransaction_downloadPDF")));

    [Fact]
    public void Counts_further_files_of_an_invoice()
    {
        var invoice = BipAndGoCrawler.ParseInvoices(Page(Row("SI1", "06/02/2026", Link("main"), Link("foreign")))).Should().ContainSingle().Subject;
        invoice.Pdf.AbsolutePath.Should().Contain("/main/");
        invoice.OtherFiles.Should().Be(1);
    }

    [Fact]
    public void Skips_rows_without_a_pdf_of_the_customer_area() =>
        BipAndGoCrawler.ParseInvoices(Page(
            Row("SI1", "06/02/2026", ""),
            Row("SI2", "bientôt", Link("x")),
            Row("SI3", "06/02/2026", """<a href="https://example.com/SaleInvoiceTransaction_downloadPDF"></a>"""))).Should().BeEmpty();
}
