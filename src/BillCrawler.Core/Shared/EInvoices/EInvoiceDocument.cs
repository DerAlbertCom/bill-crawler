using System.Xml.Linq;

namespace BillCrawler.Core.Shared.EInvoices;

/// <summary>Everything of an e-invoice a person reads on an invoice, for showing it. Amounts and dates as in the XML.</summary>
public sealed record EInvoiceDocument
{
    public bool IsCreditNote { get; init; }
    public string? Number { get; init; }
    public string? Date { get; init; }
    public string? DueDate { get; init; }
    public string? DeliveryDate { get; init; }
    public string? PeriodStart { get; init; }
    public string? PeriodEnd { get; init; }
    public string? Currency { get; init; }
    public string? BuyerReference { get; init; }
    public string? OrderNumber { get; init; }
    public IReadOnlyList<string> PrecedingInvoices { get; init; } = [];
    public IReadOnlyList<string> Notes { get; init; } = [];
    public Party Seller { get; init; } = new(null, [], null, null, []);
    public Party Buyer { get; init; } = new(null, [], null, null, []);
    public IReadOnlyList<Line> Lines { get; init; } = [];
    public IReadOnlyList<Adjustment> Adjustments { get; init; } = [];
    public IReadOnlyList<Tax> Taxes { get; init; } = [];
    public string? LineTotal { get; init; }
    public string? NetAmount { get; init; }
    public string? TaxAmount { get; init; }
    public string? GrossAmount { get; init; }
    public string? Prepaid { get; init; }
    public string? Payable { get; init; }
    public IReadOnlyList<string> Payment { get; init; } = [];
    public IReadOnlyList<Attachment> Attachments { get; init; } = [];

    public sealed record Party(string? Name, IReadOnlyList<string> Address, string? VatId, string? Id, IReadOnlyList<string> Contact);
    public sealed record Line(string? Id, string? Name, string? Description, string? Quantity, string? Unit, string? Price, string? TaxRate, string? Total,
        string? PeriodStart, string? PeriodEnd, IReadOnlyList<Adjustment> Adjustments);
    /// <summary>An allowance (discount) or a charge.</summary>
    public sealed record Adjustment(bool IsCharge, string? Reason, string? Amount);
    public sealed record Tax(string? Rate, string? Base, string? Amount, string? ExemptionReason);
    public sealed record Attachment(string? FileName, string? MimeType, string Base64);

    /// <summary>The original PDF inside the XML: one whose file name has the invoice number. Others can be anything, e.g. a time sheet.</summary>
    public byte[]? OriginalPdf()
    {
        if (Number is not { Length: > 0 } number)
            return null;
        foreach (var attachment in Attachments.Where(a => a.FileName?.Contains(number, StringComparison.OrdinalIgnoreCase) == true))
        {
            try
            {
                var content = Convert.FromBase64String(attachment.Base64);
                if (content.AsSpan().StartsWith("%PDF"u8))
                    return content;
            }
            catch (FormatException)
            {
                // Not usable; the invoice data is still there.
            }
        }
        return null;
    }

    /// <summary>Null when the text is no e-invoice.</summary>
    public static EInvoiceDocument? Read(string xml) =>
        EInvoiceXmlReader.Load(xml) is not { } root ? null
        : root.Name.LocalName == "CrossIndustryInvoice" ? ReadCii(root)
        : ReadUbl(root);

    // Both formats use each element name in one namespace only, so local names are enough here.
    private static XElement? E(XElement? element, params string[] path)
    {
        foreach (var name in path)
            element = element?.Elements().FirstOrDefault(e => e.Name.LocalName == name);
        return element;
    }

    private static IEnumerable<XElement> All(XElement? element, string name) => element?.Elements().Where(e => e.Name.LocalName == name) ?? [];
    private static string? T(XElement? element, params string[] path) => E(element, path)?.Value.Trim() is { Length: > 0 } text ? text : null;
    private static string[] Some(params string?[] texts) => texts.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t!).ToArray();
    private static string? Join(params string?[] texts) => Some(texts) is { Length: > 0 } some ? string.Join(" ", some) : null;
    private static string? Prefix(string label, string? text) => text is null ? null : $"{label} {text}";

    private static EInvoiceDocument ReadUbl(XElement root)
    {
        var totals = E(root, "LegalMonetaryTotal");
        var credit = root.Name.LocalName == "CreditNote";
        return new EInvoiceDocument
        {
            IsCreditNote = credit || T(root, "InvoiceTypeCode") == "381",
            Number = T(root, "ID"),
            Date = T(root, "IssueDate"),
            DueDate = T(root, "DueDate") ?? T(root, "PaymentMeans", "PaymentDueDate"),
            DeliveryDate = T(root, "Delivery", "ActualDeliveryDate"),
            PeriodStart = T(root, "InvoicePeriod", "StartDate"),
            PeriodEnd = T(root, "InvoicePeriod", "EndDate"),
            Currency = T(root, "DocumentCurrencyCode"),
            BuyerReference = T(root, "BuyerReference"),
            OrderNumber = T(root, "OrderReference", "ID"),
            PrecedingInvoices = Some([.. All(root, "BillingReference").Select(r => T(r, "InvoiceDocumentReference", "ID"))]),
            Notes = Some([.. All(root, "Note").Select(n => n.Value.Trim())]),
            Seller = UblParty(E(root, "AccountingSupplierParty", "Party")),
            Buyer = UblParty(E(root, "AccountingCustomerParty", "Party")),
            Lines = All(root, credit ? "CreditNoteLine" : "InvoiceLine").Select(l =>
            {
                var quantity = E(l, credit ? "CreditedQuantity" : "InvoicedQuantity");
                var item = E(l, "Item");
                return new Line(T(l, "ID"), T(item, "Name"), T(item, "Description"), quantity?.Value.Trim(), quantity?.Attribute("unitCode")?.Value,
                    T(l, "Price", "PriceAmount"), T(item, "ClassifiedTaxCategory", "Percent"), T(l, "LineExtensionAmount"),
                    T(l, "InvoicePeriod", "StartDate"), T(l, "InvoicePeriod", "EndDate"), UblAdjustments(l));
            }).ToList(),
            Adjustments = UblAdjustments(root),
            // A second TaxTotal repeats the tax in the seller's accounting currency, without subtotals.
            Taxes = All(root, "TaxTotal").SelectMany(t => All(t, "TaxSubtotal")).Select(s =>
                new Tax(T(s, "TaxCategory", "Percent"), T(s, "TaxableAmount"), T(s, "TaxAmount"), T(s, "TaxCategory", "TaxExemptionReason"))).ToList(),
            LineTotal = T(totals, "LineExtensionAmount"),
            NetAmount = T(totals, "TaxExclusiveAmount"),
            TaxAmount = T(root, "TaxTotal", "TaxAmount"),
            GrossAmount = T(totals, "TaxInclusiveAmount"),
            Prepaid = T(totals, "PrepaidAmount"),
            Payable = T(totals, "PayableAmount"),
            Payment = Some([
                .. All(root, "PaymentTerms").Select(t => T(t, "Note")),
                .. All(root, "PaymentMeans").SelectMany(m => new[]
                {
                    Prefix("Verwendungszweck:", T(m, "PaymentID")),
                    Prefix("Empfänger:", T(m, "PayeeFinancialAccount", "Name")),
                    Prefix("IBAN:", T(m, "PayeeFinancialAccount", "ID")),
                    Prefix("BIC:", T(m, "PayeeFinancialAccount", "FinancialInstitutionBranch", "ID")),
                    Prefix("Lastschrift von:", T(m, "PaymentMandate", "PayerFinancialAccount", "ID")),
                    Prefix("Mandatsreferenz:", T(m, "PaymentMandate", "ID")),
                })]),
            Attachments = Attached(root.Descendants().Where(e => e.Name.LocalName == "EmbeddedDocumentBinaryObject")),
        };
    }

    private static IReadOnlyList<Adjustment> UblAdjustments(XElement parent) =>
        All(parent, "AllowanceCharge").Select(a => new Adjustment(T(a, "ChargeIndicator") == "true", T(a, "AllowanceChargeReason"), T(a, "Amount"))).ToList();

    private static Party UblParty(XElement? party)
    {
        var address = E(party, "PostalAddress");
        return new Party(
            T(party, "PartyLegalEntity", "RegistrationName") ?? T(party, "PartyName", "Name"),
            Some([T(address, "StreetName"), T(address, "AdditionalStreetName"), .. All(address, "AddressLine").Select(a => T(a, "Line")),
                Join(T(address, "PostalZone"), T(address, "CityName")), T(address, "Country", "IdentificationCode")]),
            All(party, "PartyTaxScheme").OrderByDescending(s => T(s, "TaxScheme", "ID") == "VAT").Select(s => T(s, "CompanyID")).FirstOrDefault(),
            T(party, "PartyIdentification", "ID"),
            Some(T(party, "Contact", "Name"), T(party, "Contact", "Telephone"), T(party, "Contact", "ElectronicMail")));
    }

    private static EInvoiceDocument ReadCii(XElement root)
    {
        var document = E(root, "ExchangedDocument");
        var transaction = E(root, "SupplyChainTradeTransaction");
        var agreement = E(transaction, "ApplicableHeaderTradeAgreement");
        var settlement = E(transaction, "ApplicableHeaderTradeSettlement");
        var totals = E(settlement, "SpecifiedTradeSettlementHeaderMonetarySummation");
        return new EInvoiceDocument
        {
            IsCreditNote = T(document, "TypeCode") == "381",
            Number = T(document, "ID"),
            Date = CiiDate(E(document, "IssueDateTime")),
            DueDate = CiiDate(E(settlement, "SpecifiedTradePaymentTerms", "DueDateDateTime")),
            DeliveryDate = CiiDate(E(transaction, "ApplicableHeaderTradeDelivery", "ActualDeliverySupplyChainEvent", "OccurrenceDateTime")),
            PeriodStart = CiiDate(E(settlement, "BillingSpecifiedPeriod", "StartDateTime")),
            PeriodEnd = CiiDate(E(settlement, "BillingSpecifiedPeriod", "EndDateTime")),
            Currency = T(settlement, "InvoiceCurrencyCode"),
            BuyerReference = T(agreement, "BuyerReference"),
            OrderNumber = T(agreement, "BuyerOrderReferencedDocument", "IssuerAssignedID"),
            PrecedingInvoices = Some([.. All(settlement, "InvoiceReferencedDocument").Select(r => T(r, "IssuerAssignedID"))]),
            Notes = Some([.. All(document, "IncludedNote").Select(n => T(n, "Content"))]),
            Seller = CiiParty(E(agreement, "SellerTradeParty")),
            Buyer = CiiParty(E(agreement, "BuyerTradeParty")),
            Lines = All(transaction, "IncludedSupplyChainTradeLineItem").Select(l =>
            {
                var quantity = E(l, "SpecifiedLineTradeDelivery", "BilledQuantity");
                var line = E(l, "SpecifiedLineTradeSettlement");
                return new Line(T(l, "AssociatedDocumentLineDocument", "LineID"), T(l, "SpecifiedTradeProduct", "Name"), T(l, "SpecifiedTradeProduct", "Description"),
                    quantity?.Value.Trim(), quantity?.Attribute("unitCode")?.Value, T(l, "SpecifiedLineTradeAgreement", "NetPriceProductTradePrice", "ChargeAmount"),
                    T(line, "ApplicableTradeTax", "RateApplicablePercent"), T(line, "SpecifiedTradeSettlementLineMonetarySummation", "LineTotalAmount"),
                    CiiDate(E(line, "BillingSpecifiedPeriod", "StartDateTime")), CiiDate(E(line, "BillingSpecifiedPeriod", "EndDateTime")), CiiAdjustments(line));
            }).ToList(),
            Adjustments = CiiAdjustments(settlement),
            Taxes = All(settlement, "ApplicableTradeTax").Select(t =>
                new Tax(T(t, "RateApplicablePercent"), T(t, "BasisAmount"), T(t, "CalculatedAmount"), T(t, "ExemptionReason"))).ToList(),
            LineTotal = T(totals, "LineTotalAmount"),
            NetAmount = T(totals, "TaxBasisTotalAmount"),
            TaxAmount = T(totals, "TaxTotalAmount"),
            GrossAmount = T(totals, "GrandTotalAmount"),
            Prepaid = T(totals, "TotalPrepaidAmount"),
            Payable = T(totals, "DuePayableAmount"),
            Payment = Some([
                .. All(settlement, "SpecifiedTradePaymentTerms").SelectMany(t => new[] { T(t, "Description"), Prefix("Mandatsreferenz:", T(t, "DirectDebitMandateID")) }),
                Prefix("Verwendungszweck:", T(settlement, "PaymentReference")),
                Prefix("Gläubiger-ID:", T(settlement, "CreditorReferenceID")),
                .. All(settlement, "SpecifiedTradeSettlementPaymentMeans").SelectMany(m => new[]
                {
                    Prefix("Empfänger:", T(m, "PayeePartyCreditorFinancialAccount", "AccountName")),
                    Prefix("IBAN:", T(m, "PayeePartyCreditorFinancialAccount", "IBANID")),
                    Prefix("BIC:", T(m, "PayeeSpecifiedCreditorFinancialInstitution", "BICID")),
                    Prefix("Lastschrift von:", T(m, "PayerPartyDebtorFinancialAccount", "IBANID")),
                })]),
            Attachments = Attached(root.Descendants().Where(e => e.Name.LocalName == "AttachmentBinaryObject")),
        };
    }

    private static IReadOnlyList<Adjustment> CiiAdjustments(XElement? parent) =>
        All(parent, "SpecifiedTradeAllowanceCharge").Select(a => new Adjustment(T(a, "ChargeIndicator", "Indicator") == "true", T(a, "Reason"), T(a, "ActualAmount"))).ToList();

    private static Party CiiParty(XElement? party)
    {
        var address = E(party, "PostalTradeAddress");
        var contact = E(party, "DefinedTradeContact");
        return new Party(T(party, "Name"),
            Some(T(address, "LineOne"), T(address, "LineTwo"), T(address, "LineThree"), Join(T(address, "PostcodeCode"), T(address, "CityName")), T(address, "CountryID")),
            All(party, "SpecifiedTaxRegistration").Select(r => E(r, "ID")).OrderByDescending(id => id?.Attribute("schemeID")?.Value == "VA").FirstOrDefault()?.Value.Trim(),
            T(party, "ID"),
            Some(T(contact, "PersonName"), T(contact, "TelephoneUniversalCommunication", "CompleteNumber"), T(contact, "EmailURIUniversalCommunication", "URIID")));
    }

    /// <summary>"20260915" as "2026-09-15", as UBL writes it.</summary>
    private static string? CiiDate(XElement? element) =>
        T(element, "DateTimeString") is { } text ? text.Length == 8 && text.All(char.IsAsciiDigit) ? $"{text[..4]}-{text[4..6]}-{text[6..]}" : text : null;

    private static List<Attachment> Attached(IEnumerable<XElement> objects) =>
        objects.Select(o => new Attachment(o.Attribute("filename")?.Value, o.Attribute("mimeCode")?.Value, o.Value)).ToList();
}
