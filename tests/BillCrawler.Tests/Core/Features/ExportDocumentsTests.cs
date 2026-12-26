using System.Text;
using BillCrawler.Core.Features.Documents.ExportDocuments;
using BillCrawler.Core.Shared.Pdf;
using BillCrawler.Core.Shared.Storage;
using BillCrawler.Infrastructure.Pdf;

namespace BillCrawler.Tests.Core.Features;

public sealed class ExportDocumentsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("bill-export-").FullName;
    private readonly MemoryStore _store = new();
    private readonly FakePrinter _printer = new();
    private string Out => Path.Combine(_root, "out");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Theory]
    [InlineData("Tesla Motors Limited", "4010P0017270793", "2026/05/Tesla Motors Limited-2026-05-09-4010P0017270793.pdf")]
    [InlineData("Müller & Söhne", "INV/2026/141", "2026/05/Müller & Söhne-2026-05-09-INV_2026_141.pdf")]
    [InlineData("A<>:\"/\\|?*B", "1", "2026/05/A_________B-2026-05-09-1.pdf")]
    [InlineData("Sky Deutschland Fern...", " 180 147\t840 ", "2026/05/Sky Deutschland Fern-2026-05-09-180 147 840.pdf")]
    [InlineData("Ensemble Phoenix e. V.", "1", "2026/05/Ensemble Phoenix e. V.-2026-05-09-1.pdf")]
    [InlineData("../../etc", "..", "2026/05/_.._etc-2026-05-09-NoNumber.pdf")]
    [InlineData("CON", "1", "2026/05/_CON-2026-05-09-1.pdf")]
    [InlineData("com1.de", "1", "2026/05/_com1.de-2026-05-09-1.pdf")]
    [InlineData("Congstar", null, "2026/05/Congstar-2026-05-09-NoNumber.pdf")]
    [InlineData(null, "a\u200Eb\u0007c", "2026/05/Unknown-2026-05-09-abc.pdf")]
    public void Names_are_valid_on_every_system(string? vendor, string? number, string expected) =>
        ExportFileName.For(Invoice(vendor, number)).Should().Be(expected);

    [Theory]
    [InlineData("Tesla", "Tesla/2026/Tesla-2026-05-09-1.pdf")]
    [InlineData("Ensemble e. V.", "Ensemble e. V/2026/Ensemble e. V.-2026-05-09-1.pdf")]
    [InlineData("CON", "_CON/2026/_CON-2026-05-09-1.pdf")]
    [InlineData("../x", "_x/2026/_x-2026-05-09-1.pdf")]
    [InlineData(null, "Unknown/2026/Unknown-2026-05-09-1.pdf")]
    public void Vendor_first_makes_a_folder_per_vendor(string? vendor, string expected) =>
        ExportFileName.For(Invoice(vendor, "1"), vendorFirst: true).Should().Be(expected);

    [Fact]
    public void Decomposed_umlauts_become_composed() =>
        ExportFileName.For(Invoice("Mu\u0308ller", "1")).Should().Contain("M\u00FCller");

    [Fact]
    public void Long_names_fit_into_255_bytes()
    {
        var name = Path.GetFileName(ExportFileName.For(Invoice(new string('ü', 300), string.Concat(Enumerable.Repeat("😀", 200))), 12));
        Encoding.UTF8.GetByteCount(name).Should().BeLessThan(255);
        name.Should().NotContain("\uFFFD");
    }

    [Fact]
    public async Task Copies_the_original_pdf_and_prints_only_html_without_one()
    {
        Add("a", "invoice.pdf", DocumentKind.Pdf, "PDF-A", Invoice("Vendor", "1"));
        Add("a", "message.mail.html", DocumentKind.MailBody, "<p>a</p>", null, ProcessingStatus.Covered);
        Add("a", "AGB.pdf", DocumentKind.Pdf, "terms", null, ProcessingStatus.Covered);
        Add("receipt", "message.mail.html", DocumentKind.MailBody, "<p>paypal</p>", Invoice("PayPal", "9"), joinedTo: "mail:a");
        Add("b", "message.mail.html", DocumentKind.MailBody, "<p>b</p>", Invoice("Shop", "2"));

        var result = await Run();

        result.Should().BeEquivalentTo(new ExportDocuments.Result(1, 1, 0, 0, 0, 0, []));
        Files().Should().Equal("2026/05/Shop-2026-05-09-2.pdf", "2026/05/Vendor-2026-05-09-1.pdf");
        Read("2026/05/Vendor-2026-05-09-1.pdf").Should().Be("PDF-A");
        Read("2026/05/Shop-2026-05-09-2.pdf").Should().Be("printed <p>b</p>");
        _printer.Sessions.Should().Be(1);
    }

    [Fact]
    public async Task Goes_by_the_invoice_date_and_skips_what_was_not_parsed()
    {
        Add("late", "1.pdf", DocumentKind.Pdf, "1", Invoice("Old", "1") with { InvoiceDate = new(2025, 12, 31) });
        Add("unread", "2.pdf", DocumentKind.Pdf, "2", null, ProcessingStatus.NeedsTemplate);
        Add("ad", "3.pdf", DocumentKind.Pdf, "3", null, ProcessingStatus.NotInvoice);

        (await Run()).Should().BeEquivalentTo(new ExportDocuments.Result(0, 0, 0, 0, 0, 0, []));
        (await Run(year: 2025)).Copied.Should().Be(1);
        Files().Should().Equal("2025/12/Old-2025-12-31-1.pdf");
        _printer.Sessions.Should().Be(0);
    }

    [Fact]
    public async Task An_e_invoice_takes_the_pdf_that_came_with_it()
    {
        Add("a", "e.xml", DocumentKind.EInvoiceXml, "<x/>", Invoice("Vendor", "R7"));
        Add("a", "Terms.pdf", DocumentKind.Pdf, "terms", null, ProcessingStatus.Covered);
        Add("a", "R7.pdf", DocumentKind.Pdf, "PDF", null, ProcessingStatus.Covered);

        await Run();

        Files().Should().Equal("2026/05/Vendor-2026-05-09-R7.pdf", "2026/05/Vendor-2026-05-09-R7.xml");
        Read("2026/05/Vendor-2026-05-09-R7.pdf").Should().Be("PDF");
        Read("2026/05/Vendor-2026-05-09-R7.xml").Should().Be("<x/>");
    }

    [Fact]
    public async Task A_separate_xml_goes_along_with_the_pdf_of_the_same_invoice()
    {
        Add("a", "1.pdf", DocumentKind.Pdf, "PDF1", Invoice("Vendor", "1"));
        Add("a", "2.pdf", DocumentKind.Pdf, "PDF2", Invoice("Vendor", "2"));
        Add("a", "2.xml", DocumentKind.EInvoiceXml, "<two/>", Invoice("Vendor", "2"));
        Add("b", "3.pdf", DocumentKind.Pdf, "PDF3", Invoice("Vendor", "3"));
        Add("b", "3.xml", DocumentKind.EInvoiceXml, "<three/>", Invoice("Vendor", "R-3"));

        var result = await Run();

        result.Should().BeEquivalentTo(new ExportDocuments.Result(3, 0, 0, 2, 0, 0, []));
        Files().Should().Equal("2026/05/Vendor-2026-05-09-1.pdf", "2026/05/Vendor-2026-05-09-2.pdf", "2026/05/Vendor-2026-05-09-2.xml",
            "2026/05/Vendor-2026-05-09-3.pdf", "2026/05/Vendor-2026-05-09-3.xml");
        Read("2026/05/Vendor-2026-05-09-2.xml").Should().Be("<two/>");
    }

    [Fact]
    public async Task A_missing_xml_is_added_without_touching_the_existing_pdf()
    {
        Add("a", "1.pdf", DocumentKind.Pdf, "PDF", Invoice("Vendor", "1"));
        Add("a", "1.xml", DocumentKind.EInvoiceXml, "<x/>", Invoice("Vendor", "1"));
        await Run();
        File.Delete(Path.Combine(Out, "2026/05/Vendor-2026-05-09-1.xml"));
        File.WriteAllText(Path.Combine(Out, "2026/05/Vendor-2026-05-09-1.pdf"), "edited");

        (await Run()).XmlFiles.Should().Be(1);

        Read("2026/05/Vendor-2026-05-09-1.pdf").Should().Be("edited");
    }

    [Fact]
    public async Task Of_two_equal_pdfs_the_one_with_xml_is_exported()
    {
        Add("1", "a.pdf", DocumentKind.Pdf, "same", Invoice("Vendor", "1"));
        Add("2", "a.pdf", DocumentKind.Pdf, "same", Invoice("Vendor", "1"));
        Add("2", "a.xml", DocumentKind.EInvoiceXml, "<x/>", Invoice("Vendor", "1"));

        await Run();

        Files().Should().Equal("2026/05/Vendor-2026-05-09-1.pdf", "2026/05/Vendor-2026-05-09-1.xml");
    }

    private static string Ubl(string attachment = "") => $"""
        <Invoice xmlns="urn:oasis:names:specification:ubl:schema:xsd:Invoice-2" xmlns:cac="urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2" xmlns:cbc="urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2">
          <cbc:ID>R8</cbc:ID><cbc:IssueDate>2026-05-09</cbc:IssueDate><cbc:DocumentCurrencyCode>EUR</cbc:DocumentCurrencyCode>{attachment}
          <cac:AccountingSupplierParty><cac:Party><cac:PartyLegalEntity><cbc:RegistrationName>A &amp; B &lt;GmbH&gt;</cbc:RegistrationName></cac:PartyLegalEntity></cac:Party></cac:AccountingSupplierParty>
          <cac:AllowanceCharge><cbc:ChargeIndicator>false</cbc:ChargeIndicator><cbc:AllowanceChargeReason>Treue</cbc:AllowanceChargeReason><cbc:Amount>10.00</cbc:Amount></cac:AllowanceCharge>
          <cac:TaxTotal><cbc:TaxAmount>232.75</cbc:TaxAmount><cac:TaxSubtotal><cbc:TaxableAmount>1225.00</cbc:TaxableAmount><cbc:TaxAmount>232.75</cbc:TaxAmount><cac:TaxCategory><cbc:Percent>19.00</cbc:Percent></cac:TaxCategory></cac:TaxSubtotal></cac:TaxTotal>
          <cac:LegalMonetaryTotal><cbc:LineExtensionAmount>1235.00</cbc:LineExtensionAmount><cbc:TaxExclusiveAmount>1225.00</cbc:TaxExclusiveAmount><cbc:TaxInclusiveAmount>1457.75</cbc:TaxInclusiveAmount><cbc:PayableAmount>1457.75</cbc:PayableAmount></cac:LegalMonetaryTotal>
          <cac:InvoiceLine><cbc:ID>1</cbc:ID><cbc:InvoicedQuantity unitCode="HUR">2.5</cbc:InvoicedQuantity><cbc:LineExtensionAmount>1235.00</cbc:LineExtensionAmount><cac:Item><cbc:Name>Beratung</cbc:Name></cac:Item><cac:Price><cbc:PriceAmount>494.00</cbc:PriceAmount></cac:Price></cac:InvoiceLine>
        </Invoice>
        """;

    [Fact]
    public async Task An_e_invoice_without_a_pdf_is_exported_as_xml_and_as_a_page_made_from_it()
    {
        Add("a", "e.xml", DocumentKind.EInvoiceXml, Ubl(), Invoice("Vendor", "R8"));
        Add("a", "message.mail.html", DocumentKind.MailBody, "<p>mail</p>", null, ProcessingStatus.Covered);

        (await Run()).FromXml.Should().Be(1);

        Files().Should().Equal("2026/05/Vendor-2026-05-09-R8.pdf", "2026/05/Vendor-2026-05-09-R8.xml");
        Read("2026/05/Vendor-2026-05-09-R8.xml").Should().Be(Ubl());
        var page = Read("2026/05/Vendor-2026-05-09-R8.pdf");
        page.Should().Contain("Rechnung R8").And.Contain("09.05.2026").And.Contain("A &amp; B &lt;GmbH&gt;").And.Contain("Beratung")
            .And.Contain("2,5 Std.").And.Contain("Nachlass (Treue)").And.Contain("-10,00 EUR").And.Contain("1.457,75 EUR");
        (await Run()).Existing.Should().Be(1);
    }

    [Theory]
    [InlineData("Invoice_R8.pdf", "%PDF original")]
    [InlineData("timesheet.pdf", "printed ")]
    public async Task An_e_invoice_with_its_own_pdf_inside_uses_that_one(string fileName, string expected)
    {
        var inside = Convert.ToBase64String("%PDF original"u8);
        Add("a", "e.xml", DocumentKind.EInvoiceXml, Ubl($"""<cac:AdditionalDocumentReference><cac:Attachment><cbc:EmbeddedDocumentBinaryObject mimeCode="application/pdf" filename="{fileName}">{inside}</cbc:EmbeddedDocumentBinaryObject></cac:Attachment></cac:AdditionalDocumentReference>"""), Invoice("Vendor", "R8"));

        await Run();

        Read("2026/05/Vendor-2026-05-09-R8.pdf").Should().StartWith(expected);
    }

    [Fact]
    public async Task An_invoice_only_there_as_an_image_is_reported()
    {
        Add("scan", "scan.png", DocumentKind.Image, "x", Invoice("Vendor", "1"));
        (await Run()).Problems.Should().ContainSingle().Which.Should().Contain("scan");
    }

    [Fact]
    public async Task Same_file_is_exported_once_and_a_different_one_gets_a_suffix()
    {
        Add("1", "a.pdf", DocumentKind.Pdf, "same", Invoice("Vendor", "1"));
        Add("2", "a.pdf", DocumentKind.Pdf, "same", Invoice("Vendor", "1"));
        Add("3", "a.pdf", DocumentKind.Pdf, "other", Invoice("VENDOR", "1"));
        Add("4", "a.pdf", DocumentKind.Pdf, "real -2", Invoice("Vendor", "1-2"));

        var result = await Run();

        result.Copied.Should().Be(3);
        result.Duplicates.Should().Be(1);
        Files().Select(Read).Should().BeEquivalentTo("same", "other", "real -2");
    }

    [Fact]
    public async Task Vendor_folders_that_differ_only_in_case_are_one()
    {
        Add("1", "a.pdf", DocumentKind.Pdf, "1", Invoice("SEEGER", "1"));
        Add("2", "a.pdf", DocumentKind.Pdf, "2", Invoice("Seeger", "2"));

        await Run(vendorFirst: true);
        (await Run(vendorFirst: true)).Existing.Should().Be(2);

        Files().Should().Equal("SEEGER/2026/SEEGER-2026-05-09-1.pdf", "SEEGER/2026/Seeger-2026-05-09-2.pdf");
    }

    [Fact]
    public async Task A_second_run_keeps_files_unless_told_to_overwrite()
    {
        Add("a", "a.pdf", DocumentKind.Pdf, "PDF", Invoice("Vendor", "1"));
        await Run();
        File.WriteAllText(Path.Combine(Out, "2026/05/Vendor-2026-05-09-1.pdf"), "edited");

        (await Run()).Existing.Should().Be(1);
        Read("2026/05/Vendor-2026-05-09-1.pdf").Should().Be("edited");

        (await Run(overwrite: true)).Copied.Should().Be(1);
        Read("2026/05/Vendor-2026-05-09-1.pdf").Should().Be("PDF");
    }

    [Theory]
    [InlineData("https://x.de/logo.png", "image", true)]
    [InlineData("https://x.de/a.js", "script", false)]
    [InlineData("https://x.de/frame", "document", false)]
    [InlineData("file:///etc/passwd", "image", false)]
    public void Mails_may_only_load_images_styles_and_fonts_from_the_web(string url, string type, bool allowed) =>
        PlaywrightHtmlPdfPrinter.IsAllowed(url, type).Should().Be(allowed);

    private Task<ExportDocuments.Result> Run(int year = 2026, bool overwrite = false, bool vendorFirst = false) =>
        new ExportDocuments.Handler(_store, _printer).HandleAsync(new ExportDocuments.Command(year, Out, overwrite, VendorFirst: vendorFirst), CancellationToken.None);

    private List<string> Files() => Directory.Exists(Out)
        ? Directory.GetFiles(Out, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(Out, f).Replace('\\', '/')).Order(StringComparer.Ordinal).ToList()
        : [];

    private string Read(string name) => File.ReadAllText(Path.Combine(Out, name));

    private static InvoiceData Invoice(string? vendor, string? number) =>
        new() { VendorName = vendor, InvoiceNumber = number, InvoiceDate = new(2026, 5, 9), GrossAmount = 1 };

    private void Add(string item, string file, DocumentKind kind, string content, InvoiceData? invoice, ProcessingStatus status = ProcessingStatus.Parsed, string? joinedTo = null)
    {
        var path = Path.Combine(_root, $"{item}_{file}");
        File.WriteAllText(path, content);
        _store.Documents.Add((new CollectedDocument($"{item}/{file}", path, file, "", kind,
            new SourceInfo("mail", item, "a@b.de", "s", new DateTimeOffset(2026, 5, 10, 0, 0, 0, TimeSpan.Zero), JoinedTo: joinedTo)),
            new ProcessingResult(status, null, invoice, [], DateTimeOffset.UnixEpoch)));
    }

    private sealed class FakePrinter : IHtmlPdfPrinter, IHtmlPdfSession
    {
        public int Sessions { get; private set; }

        public Task<IHtmlPdfSession> StartAsync(bool loadImages, CancellationToken ct)
        {
            Sessions++;
            return Task.FromResult<IHtmlPdfSession>(this);
        }

        public Task<byte[]> PrintAsync(string html, CancellationToken ct) => Task.FromResult(Encoding.UTF8.GetBytes("printed " + html));
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class MemoryStore : IDocumentStore
    {
        public List<(CollectedDocument Doc, ProcessingResult Result)> Documents { get; } = [];

        public IAsyncEnumerable<CollectedDocument> ListAsync(CancellationToken ct = default) => Documents.Select(d => d.Doc).ToAsyncEnumerable();
        public Task<ProcessingResult?> GetResultAsync(CollectedDocument document, CancellationToken ct = default) =>
            Task.FromResult<ProcessingResult?>(Documents.First(d => d.Doc == document).Result);

        public bool Exists(SourceInfo source) => throw new NotSupportedException();
        public Task<IReadOnlyList<CollectedDocument>> SaveAsync(SourceInfo source, IReadOnlyList<IncomingFile> files, CancellationToken ct = default) => throw new NotSupportedException();
        public Task UpdateSourceAsync(SourceInfo source, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<SourceInfo?> GetSourceAsync(SourceInfo source, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<CollectedDocument?> GetAsync(string id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SaveResultAsync(CollectedDocument document, ProcessingResult result, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
