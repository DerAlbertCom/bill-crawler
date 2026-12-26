using System.Text;
using BillCrawler.Core.Shared.Templates;

namespace BillCrawler.Core.Features.Templates.LearnTemplate;

/// <summary>Prompt and JSON schema for template learning. Kept in the slice: no other feature talks to the AI this way.</summary>
internal static class LearnTemplatePrompt
{
    public const string SchemaName = "invoice_template";

    /// <summary>
    /// Claude's structured outputs allow at most 16 nullable or union-typed parameters per schema. Missing values are
    /// therefore empty strings; only the per-field rules stay nullable (8 unions).
    /// </summary>
    public const int MaxUnionParameters = 16;

    public const string System = """
        You turn invoices into deterministic parsing templates for an invoice-processing system.

        You receive the plain text of one invoice exactly as the system extracts it (PDF text layer or mail body).
        Do two things:

        1. Extract the invoice data from the text ("invoice"). Use ISO dates (YYYY-MM-DD) and plain decimal
           numbers with a dot (1234.56). Use an empty string for values the document does not contain; never invent
           one. invoiceDate and grossAmount are required. invoiceNumber may be empty when the document has none
           (small receipts); then set fields.invoiceNumber to null.
           Set isInvoice to false (and explain in reason, otherwise leave reason empty) when the text is not an invoice, credit note,
           receipt or statement, such as a newsletter, an order confirmation without amounts, or a shipping notice.
           A statement is an overview of charges over a period with a total to pay or already paid (e.g. a monthly list of
           parking sessions or trips); it counts, with invoiceDate = the statement date (or the end of the period when it
           has no date of its own) and grossAmount = the total of the period.
           Set documentType: Invoice for an invoice or credit note, Receipt for a payment receipt, Statement for a statement.

        2. Write a template ("template") that extracts the same values from this and every future invoice of the
           same vendor and layout, without any AI. The template is applied to the same kind of text.

        Template rules:
        - match.requiredText: 2 to 4 strings that appear in every invoice of this vendor and layout and identify
          it. Never use values that change per invoice (numbers, dates, amounts, customer name).
          A vendor often sends several layouts (old and new designs, subscription renewal vs. single purchase,
          payment receipt vs. refund), and payment providers such as PayPal, Stripe or Apple send receipts for
          many merchants. Legal company name, VAT id (USt-IdNr.), commercial register number, imprint and footer
          text appear in all of them, so they name the vendor but not the layout. Use at most two such strings,
          and include at least one that only this layout has: a fixed heading or the label your amount or date
          pattern is anchored on (e.g. "Von dir bezahlt" or "Gesamtbetrag"). Then the template matches only
          documents its patterns can read. For a payment provider's receipt, read the merchant with
          fields.vendorName instead of putting it in requiredText.
        - match.senderDomains: the vendor's mail domain when the sender is known and belongs to the vendor;
          otherwise an empty list.
        - fields: one rule per field, or null when the invoice has no such field.
          * pattern: a .NET regular expression, applied with IgnoreCase and Multiline, that contains exactly one
            named group (?<value>...) capturing the raw value. Anchor it on the stable label next to the value
            (e.g. "Rechnungsnummer:?\s*(?<value>[A-Z0-9-]+)"), not on the value itself. Allow for variable
            whitespace with \s* or \s+. Keep it simple and avoid nested quantifiers.
          * constant: a fixed value instead of a pattern, e.g. "EUR" when the currency is implied. Set pattern
            to an empty string when you use constant, and constant to an empty string when you use pattern.
          * type: Text, Date or Decimal.
          * dateFormat: for Date, the .NET format of the captured text, e.g. "dd.MM.yyyy" or "d. MMMM yyyy";
            otherwise an empty string.
          * culture: for Date and Decimal, e.g. "de-DE" for 1.234,56 or "en-US" for 1,234.56; otherwise an empty string.
            An amount in parentheses is negative: capture the parentheses too, e.g. (?<value>\(?[\d,]+\.\d{2}\)?).
          * pick: First, or Last when the label appears more than once and the last occurrence is the right one
            (e.g. a final total after subtotals).
        - fields.vendorName: null for a vendor's own invoices. Use a pattern only when the layout is shared by many
          vendors, e.g. a PayPal, Stripe or app-store receipt naming the merchant ("Händler (?<value>.+)$" or the
          line after "Zahlung an"). Then templateId and template.vendorName name the provider and layout
          (e.g. "paypal-beleg", "PayPal"), not the merchant, and requiredText contains no merchant name, so one
          template serves every merchant. Prefer the provider's transaction code as invoiceNumber: the merchant's
          order number is often missing.
        - grossAmount is the total amount to pay including VAT. netAmount is the total without VAT, taxAmount the
          total VAT.
        - templateId: a short lowercase slug for vendor and layout, e.g. "telekom-mobilfunk".
        """;

    public static string FirstMessage(string text, string? sender, string? subject, string? hint)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Sender: {sender ?? "unknown"}");
        if (!string.IsNullOrWhiteSpace(subject))
            sb.AppendLine($"Mail subject: {subject}");
        if (!string.IsNullOrWhiteSpace(hint))
            sb.AppendLine($"Note from the user: {hint}");
        sb.AppendLine();
        sb.AppendLine("<document>");
        sb.AppendLine(text);
        sb.AppendLine("</document>");
        return sb.ToString();
    }

    public static string Feedback(IEnumerable<string> problems) =>
        "I applied your template to the same text and it did not reproduce your extracted values:\n" +
        string.Join("\n", problems.Select(p => "- " + p)) +
        "\n\nFix the template and return the complete corrected JSON. Change the invoice values only if they were wrong.";

    private const string Rule = """
        {
          "type": "object",
          "additionalProperties": false,
          "required": ["pattern", "constant", "type", "dateFormat", "culture", "pick"],
          "properties": {
            "pattern": { "type": "string" },
            "constant": { "type": "string" },
            "type": { "type": "string", "enum": ["Text", "Date", "Decimal"] },
            "dateFormat": { "type": "string" },
            "culture": { "type": "string" },
            "pick": { "type": "string", "enum": ["First", "Last"] }
          }
        }
        """;

    private static readonly string[] FieldNames =
        ["invoiceNumber", "invoiceDate", "dueDate", "netAmount", "taxAmount", "grossAmount", "currency", "customerNumber"];

    /// <summary>The template can also read the vendor; the extracted invoice has vendorName anyway.</summary>
    private static readonly string[] TemplateFieldNames = ["vendorName", .. FieldNames];

    public static readonly string Schema = $$"""
        {
          "type": "object",
          "additionalProperties": false,
          "required": ["isInvoice", "reason", "documentType", "invoice", "template"],
          "$defs": { "rule": {{Rule}} },
          "properties": {
            "isInvoice": { "type": "boolean" },
            "reason": { "type": "string" },
            "documentType": { "type": "string", "enum": ["Invoice", "Receipt", "Statement"] },
            "invoice": {
              "type": "object",
              "additionalProperties": false,
              "required": ["vendorName", {{string.Join(", ", FieldNames.Select(f => $"\"{f}\""))}}],
              "properties": {
                "vendorName": { "type": "string" },
                {{string.Join(",\n", FieldNames.Select(f => $"\"{f}\": {{ \"type\": \"string\" }}"))}}
              }
            },
            "template": {
              "type": "object",
              "additionalProperties": false,
              "required": ["templateId", "vendorName", "match", "fields"],
              "properties": {
                "templateId": { "type": "string" },
                "vendorName": { "type": "string" },
                "match": {
                  "type": "object",
                  "additionalProperties": false,
                  "required": ["requiredText", "senderDomains"],
                  "properties": {
                    "requiredText": { "type": "array", "items": { "type": "string" } },
                    "senderDomains": { "type": "array", "items": { "type": "string" } }
                  }
                },
                "fields": {
                  "type": "object",
                  "additionalProperties": false,
                  "required": [{{string.Join(", ", TemplateFieldNames.Select(f => $"\"{f}\""))}}],
                  "properties": {
                    {{string.Join(",\n", TemplateFieldNames.Select(f => $"\"{f}\": {{ \"anyOf\": [{{ \"$ref\": \"#/$defs/rule\" }}, {{ \"type\": \"null\" }}] }}"))}}
                  }
                }
              }
            }
          }
        }
        """;

    /// <summary>The AI's answer, deserialized with web (camelCase) defaults.</summary>
    /// <param name="DocumentType">Invoice, Receipt or Statement; anything else counts as an invoice.</param>
    public sealed record Response(bool IsInvoice, string? Reason, string? DocumentType, ExtractedInvoice Invoice, TemplateDraft Template);

    public sealed record ExtractedInvoice(
        string? VendorName,
        string? InvoiceNumber,
        string? InvoiceDate,
        string? DueDate,
        string? NetAmount,
        string? TaxAmount,
        string? GrossAmount,
        string? Currency,
        string? CustomerNumber);

    public sealed record TemplateDraft(string TemplateId, string VendorName, TemplateMatch Match, TemplateFields Fields);
}
