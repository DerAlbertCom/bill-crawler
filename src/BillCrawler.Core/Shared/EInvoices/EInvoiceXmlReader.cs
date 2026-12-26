using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using BillCrawler.Core.Shared.Storage;

namespace BillCrawler.Core.Shared.EInvoices;

/// <summary>
/// Reads the core fields of structured e-invoices with nothing but System.Xml.Linq:
/// UN/CEFACT CII (ZUGFeRD 2.x, Factur-X, XRechnung CII) and OASIS UBL (XRechnung UBL, Peppol).
/// When a document carries such XML, no template or AI is needed.
/// </summary>
public static class EInvoiceXmlReader
{
    private static readonly XNamespace Rsm = "urn:un:unece:uncefact:data:standard:CrossIndustryInvoice:100";
    private static readonly XNamespace Ram = "urn:un:unece:uncefact:data:standard:ReusableAggregateBusinessInformationEntity:100";
    private static readonly XNamespace Udt = "urn:un:unece:uncefact:data:standard:UnqualifiedDataType:100";
    private static readonly XNamespace Cbc = "urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2";
    private static readonly XNamespace Cac = "urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2";

    /// <summary>File names under which ZUGFeRD / Factur-X / XRechnung embed their XML in a PDF.</summary>
    public static readonly string[] KnownEmbeddedFileNames = ["factur-x.xml", "zugferd-invoice.xml", "xrechnung.xml", "zugferd.xml", "ZUGFeRD-invoice.xml"];

    public static bool TryRead(string xml, out InvoiceData invoice)
    {
        invoice = null!;
        if (Load(xml) is not { } root)
            return false;
        invoice = root.Name == Rsm + "CrossIndustryInvoice" ? ReadCii(root) : ReadUbl(root);
        return true;
    }

    /// <summary>The root element of a CII or UBL invoice; null for anything else.</summary>
    internal static XElement? Load(string xml)
    {
        XDocument doc;
        try
        {
            // DTDs are refused: invoice XML comes from outside and must not resolve external entities.
            // A byte order mark left in the string (bytes decoded without detecting it) makes the XML invalid.
            using var reader = XmlReader.Create(new StringReader(xml.TrimStart('\uFEFF')), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            doc = XDocument.Load(reader);
        }
        catch (XmlException)
        {
            return null;
        }

        return doc.Root is { } root
               && (root.Name == Rsm + "CrossIndustryInvoice"
                   || (root.Name.LocalName is "Invoice" or "CreditNote" && root.Name.NamespaceName.StartsWith("urn:oasis:names:specification:ubl:schema:xsd:", StringComparison.Ordinal)))
            ? root
            : null;
    }

    private static InvoiceData ReadCii(XElement root)
    {
        var document = root.Element(Rsm + "ExchangedDocument");
        var transaction = root.Element(Rsm + "SupplyChainTradeTransaction");
        var agreement = transaction?.Element(Ram + "ApplicableHeaderTradeAgreement");
        var settlement = transaction?.Element(Ram + "ApplicableHeaderTradeSettlement");
        var totals = settlement?.Element(Ram + "SpecifiedTradeSettlementHeaderMonetarySummation");

        return new InvoiceData
        {
            VendorName = agreement?.Element(Ram + "SellerTradeParty")?.Element(Ram + "Name")?.Value.Trim(),
            InvoiceNumber = document?.Element(Ram + "ID")?.Value.Trim(),
            InvoiceDate = CiiDate(document?.Element(Ram + "IssueDateTime")),
            DueDate = CiiDate(settlement?.Element(Ram + "SpecifiedTradePaymentTerms")?.Element(Ram + "DueDateDateTime")),
            NetAmount = Amount(totals?.Element(Ram + "TaxBasisTotalAmount")),
            TaxAmount = Amount(totals?.Elements(Ram + "TaxTotalAmount").FirstOrDefault()),
            GrossAmount = Amount(totals?.Element(Ram + "GrandTotalAmount")),
            Currency = settlement?.Element(Ram + "InvoiceCurrencyCode")?.Value.Trim(),
            CustomerNumber = agreement?.Element(Ram + "BuyerTradeParty")?.Element(Ram + "ID")?.Value.Trim(),
            Origin = "e-invoice:cii",
        };
    }

    private static InvoiceData ReadUbl(XElement root)
    {
        var seller = root.Element(Cac + "AccountingSupplierParty")?.Element(Cac + "Party");
        var totals = root.Element(Cac + "LegalMonetaryTotal");
        return new InvoiceData
        {
            VendorName = (seller?.Element(Cac + "PartyLegalEntity")?.Element(Cbc + "RegistrationName")
                          ?? seller?.Element(Cac + "PartyName")?.Element(Cbc + "Name"))?.Value.Trim(),
            InvoiceNumber = root.Element(Cbc + "ID")?.Value.Trim(),
            InvoiceDate = IsoDate(root.Element(Cbc + "IssueDate")),
            DueDate = IsoDate(root.Element(Cbc + "DueDate") ?? root.Element(Cac + "PaymentMeans")?.Element(Cbc + "PaymentDueDate")),
            NetAmount = Amount(totals?.Element(Cbc + "TaxExclusiveAmount")),
            TaxAmount = Amount(root.Element(Cac + "TaxTotal")?.Element(Cbc + "TaxAmount")),
            GrossAmount = Amount(totals?.Element(Cbc + "PayableAmount") ?? totals?.Element(Cbc + "TaxInclusiveAmount")),
            Currency = root.Element(Cbc + "DocumentCurrencyCode")?.Value.Trim(),
            CustomerNumber = root.Element(Cac + "AccountingCustomerParty")?.Element(Cac + "Party")?.Element(Cac + "PartyIdentification")?.Element(Cbc + "ID")?.Value.Trim(),
            Origin = "e-invoice:ubl",
        };
    }

    /// <summary>CII dates are <c>&lt;udt:DateTimeString format="102"&gt;20250131&lt;/udt:DateTimeString&gt;</c>.</summary>
    private static DateOnly? CiiDate(XElement? element)
    {
        var value = element?.Element(Udt + "DateTimeString")?.Value.Trim();
        return DateOnly.TryParseExact(value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
    }

    private static DateOnly? IsoDate(XElement? element) =>
        DateOnly.TryParseExact(element?.Value.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    private static decimal? Amount(XElement? element) =>
        decimal.TryParse(element?.Value.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : null;
}
