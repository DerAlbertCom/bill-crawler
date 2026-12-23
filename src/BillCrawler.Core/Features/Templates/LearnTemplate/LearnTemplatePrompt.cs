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
           numbers with a dot (1234.56). Use an empty string for values the document does not contain.
           Set isInvoice to false (and explain in reason, otherwise leave reason empty) when the text is not an invoice, credit note or receipt,
           such as a newsletter, an order confirmation without amounts, or a shipping notice.

        2. Write a template ("template") that extracts the same values from this and every future invoice of the
           same vendor and layout, without any AI. The template is applied to the same kind of text.

        Template rules:
        - match.requiredText: 2 to 4 strings that appear in every invoice of this vendor and layout and identify
          it: legal company name, VAT id (USt-IdNr.), commercial register number, a fixed heading. Never use
          values that change per invoice (numbers, dates, amounts, customer name).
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
          * pick: First, or Last when the label appears more than once and the last occurrence is the right one
            (e.g. a final total after subtotals).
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

    public static readonly string Schema = $$"""
        {
          "type": "object",
          "additionalProperties": false,
          "required": ["isInvoice", "reason", "invoice", "template"],
          "$defs": { "rule": {{Rule}} },
          "properties": {
            "isInvoice": { "type": "boolean" },
            "reason": { "type": "string" },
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
                  "required": [{{string.Join(", ", FieldNames.Select(f => $"\"{f}\""))}}],
                  "properties": {
                    {{string.Join(",\n", FieldNames.Select(f => $"\"{f}\": {{ \"anyOf\": [{{ \"$ref\": \"#/$defs/rule\" }}, {{ \"type\": \"null\" }}] }}"))}}
                  }
                }
              }
            }
          }
        }
        """;

    /// <summary>The AI's answer, deserialized with web (camelCase) defaults.</summary>
    public sealed record Response(bool IsInvoice, string? Reason, ExtractedInvoice Invoice, TemplateDraft Template);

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
