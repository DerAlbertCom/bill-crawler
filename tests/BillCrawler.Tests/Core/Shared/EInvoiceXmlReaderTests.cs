using BillCrawler.Core.Shared.EInvoices;

namespace BillCrawler.Tests.Core.Shared;

public class EInvoiceXmlReaderTests
{
    private const string Cii = """
        <?xml version="1.0" encoding="UTF-8"?>
        <rsm:CrossIndustryInvoice xmlns:rsm="urn:un:unece:uncefact:data:standard:CrossIndustryInvoice:100"
            xmlns:ram="urn:un:unece:uncefact:data:standard:ReusableAggregateBusinessInformationEntity:100"
            xmlns:udt="urn:un:unece:uncefact:data:standard:UnqualifiedDataType:100">
          <rsm:ExchangedDocument>
            <ram:ID>471102</ram:ID>
            <ram:TypeCode>380</ram:TypeCode>
            <ram:IssueDateTime><udt:DateTimeString format="102">20261105</udt:DateTimeString></ram:IssueDateTime>
          </rsm:ExchangedDocument>
          <rsm:SupplyChainTradeTransaction>
            <ram:ApplicableHeaderTradeAgreement>
              <ram:SellerTradeParty><ram:Name>Lieferant GmbH</ram:Name></ram:SellerTradeParty>
              <ram:BuyerTradeParty><ram:ID>GE2020211</ram:ID><ram:Name>Kunde AG</ram:Name></ram:BuyerTradeParty>
            </ram:ApplicableHeaderTradeAgreement>
            <ram:ApplicableHeaderTradeSettlement>
              <ram:InvoiceCurrencyCode>EUR</ram:InvoiceCurrencyCode>
              <ram:SpecifiedTradePaymentTerms>
                <ram:DueDateDateTime><udt:DateTimeString format="102">20261205</udt:DateTimeString></ram:DueDateDateTime>
              </ram:SpecifiedTradePaymentTerms>
              <ram:SpecifiedTradeSettlementHeaderMonetarySummation>
                <ram:TaxBasisTotalAmount>473.00</ram:TaxBasisTotalAmount>
                <ram:TaxTotalAmount currencyID="EUR">56.87</ram:TaxTotalAmount>
                <ram:GrandTotalAmount>529.87</ram:GrandTotalAmount>
              </ram:SpecifiedTradeSettlementHeaderMonetarySummation>
            </ram:ApplicableHeaderTradeSettlement>
          </rsm:SupplyChainTradeTransaction>
        </rsm:CrossIndustryInvoice>
        """;

    private const string Ubl = """
        <?xml version="1.0" encoding="UTF-8"?>
        <Invoice xmlns="urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"
            xmlns:cac="urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2"
            xmlns:cbc="urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2">
          <cbc:ID>RE-9001</cbc:ID>
          <cbc:IssueDate>2026-10-01</cbc:IssueDate>
          <cbc:DueDate>2026-10-31</cbc:DueDate>
          <cbc:DocumentCurrencyCode>EUR</cbc:DocumentCurrencyCode>
          <cac:AccountingSupplierParty><cac:Party>
            <cac:PartyLegalEntity><cbc:RegistrationName>Stadtwerke Muster</cbc:RegistrationName></cac:PartyLegalEntity>
          </cac:Party></cac:AccountingSupplierParty>
          <cac:TaxTotal><cbc:TaxAmount currencyID="EUR">19.00</cbc:TaxAmount></cac:TaxTotal>
          <cac:LegalMonetaryTotal>
            <cbc:TaxExclusiveAmount currencyID="EUR">100.00</cbc:TaxExclusiveAmount>
            <cbc:PayableAmount currencyID="EUR">119.00</cbc:PayableAmount>
          </cac:LegalMonetaryTotal>
        </Invoice>
        """;

    [Fact]
    public void Reads_xml_with_a_leading_byte_order_mark()
    {
        Assert.True(EInvoiceXmlReader.TryRead("\uFEFF" + Cii, out var inv));
        Assert.Equal("471102", inv.InvoiceNumber);
    }

    [Fact]
    public void Reads_cii_zugferd_facturx()
    {
        Assert.True(EInvoiceXmlReader.TryRead(Cii, out var inv));
        Assert.Equal("Lieferant GmbH", inv.VendorName);
        Assert.Equal("471102", inv.InvoiceNumber);
        Assert.Equal(new DateOnly(2026, 11, 5), inv.InvoiceDate);
        Assert.Equal(new DateOnly(2026, 12, 5), inv.DueDate);
        Assert.Equal(473.00m, inv.NetAmount);
        Assert.Equal(56.87m, inv.TaxAmount);
        Assert.Equal(529.87m, inv.GrossAmount);
        Assert.Equal("EUR", inv.Currency);
        Assert.Equal("GE2020211", inv.CustomerNumber);
        Assert.Equal("e-invoice:cii", inv.Origin);
    }

    [Fact]
    public void Reads_ubl_xrechnung()
    {
        Assert.True(EInvoiceXmlReader.TryRead(Ubl, out var inv));
        Assert.Equal("Stadtwerke Muster", inv.VendorName);
        Assert.Equal("RE-9001", inv.InvoiceNumber);
        Assert.Equal(new DateOnly(2026, 10, 1), inv.InvoiceDate);
        Assert.Equal(new DateOnly(2026, 10, 31), inv.DueDate);
        Assert.Equal(100.00m, inv.NetAmount);
        Assert.Equal(19.00m, inv.TaxAmount);
        Assert.Equal(119.00m, inv.GrossAmount);
        Assert.Equal("e-invoice:ubl", inv.Origin);
    }

    [Theory]
    [InlineData("<html><body>Rechnung</body></html>")]
    [InlineData("not xml at all")]
    [InlineData("<?xml version=\"1.0\"?><!DOCTYPE x [<!ENTITY e SYSTEM \"file:///etc/passwd\">]><x>&e;</x>")]
    public void Rejects_other_documents(string xml) =>
        Assert.False(EInvoiceXmlReader.TryRead(xml, out _));
}
