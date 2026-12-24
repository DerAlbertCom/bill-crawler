using BillCrawler.Core.Features.Templates.LearnTemplate;
using BillCrawler.Core.Shared.Templates;

namespace BillCrawler.Tests.Core.Features;

public class LearnTemplateVerifyTests
{
    private const string Text = """
        Beispiel Energie AG
        Rechnung Nr. 2026/4711
        Datum 01.12.2026
        Summe brutto 84,90 EUR
        """;

    private static readonly LearnTemplatePrompt.ExtractedInvoice Expected =
        new("Beispiel Energie AG", "2026/4711", "2026-12-01", null, null, null, "84.90", "EUR", null);

    private static ParsingTemplate Template(string grossPattern = @"Summe brutto\s+(?<value>[\d.,]+)") => new()
    {
        Match = new TemplateMatch { RequiredText = ["Beispiel Energie AG"] },
        Fields = new TemplateFields
        {
            InvoiceNumber = new FieldRule { Pattern = @"Rechnung Nr\.\s*(?<value>\S+)" },
            InvoiceDate = new FieldRule { Pattern = @"Datum\s+(?<value>\d{2}\.\d{2}\.\d{4})", Type = FieldType.Date, DateFormat = "dd.MM.yyyy" },
            GrossAmount = new FieldRule { Pattern = grossPattern, Type = FieldType.Decimal, Culture = "de-DE" },
            Currency = new FieldRule { Pattern = @"Summe brutto\s+[\d.,]+\s+(?<value>[A-Z]{3})" },
        },
    };

    [Theory]
    [InlineData("Statement", BillCrawler.Core.Shared.Storage.DocumentType.Statement)]
    [InlineData("receipt", BillCrawler.Core.Shared.Storage.DocumentType.Receipt)]
    [InlineData("Invoice", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Only_a_statement_or_receipt_is_noted_in_the_template(string? answer, BillCrawler.Core.Shared.Storage.DocumentType? expected) =>
        LearnTemplate.Handler.DocumentTypeOf(answer).Should().Be(expected);

    [Fact]
    public void Accepts_a_template_that_reproduces_the_values() =>
        LearnTemplate.Verify(Template(), Expected, Text, null).Should().BeEmpty();

    [Fact]
    public void Reports_a_value_mismatch()
    {
        var problems = LearnTemplate.Verify(Template(@"Datum\s+(?<value>\d+)"), Expected, Text, null);
        problems.Should().Contain(p => p.StartsWith("fields.grossAmount produced \"1\""));
    }

    [Fact]
    public void Reports_anchor_text_missing_from_document()
    {
        var template = Template();
        template.Match.RequiredText = ["Andere Firma GmbH"];
        LearnTemplate.Verify(template, Expected, Text, null).Should().Contain(p => p.Contains("does not appear"));
    }

    [Fact]
    public void Reports_required_values_the_ai_left_out()
    {
        var problems = LearnTemplate.Verify(Template(), Expected with { InvoiceDate = null }, Text, null);
        problems.Should().Contain(p => p.Contains("invoice.invoiceDate is required"));
    }

    [Fact]
    public void An_invoice_without_a_number_needs_no_number()
    {
        LearnTemplate.Handler.MissingRequired(Expected with { InvoiceNumber = null }).Should().BeEmpty();
        LearnTemplate.Handler.MissingRequired(Expected with { InvoiceDate = "", GrossAmount = null }).Should().Equal("invoiceDate", "grossAmount");
    }

    [Fact]
    public void Schema_is_valid_json() =>
        System.Text.Json.JsonDocument.Parse(LearnTemplatePrompt.Schema).Dispose();

    /// <summary>Claude rejects schemas with more than 16 parameters using type arrays or anyOf (400 invalid_request_error).</summary>
    [Fact]
    public void Schema_stays_within_the_union_parameter_limit()
    {
        using var doc = System.Text.Json.JsonDocument.Parse(LearnTemplatePrompt.Schema);
        CountUnions(doc.RootElement).Should().BeInRange(1, LearnTemplatePrompt.MaxUnionParameters);

        static int CountUnions(System.Text.Json.JsonElement e)
        {
            if (e.ValueKind == System.Text.Json.JsonValueKind.Array)
                return e.EnumerateArray().Sum(CountUnions);
            if (e.ValueKind != System.Text.Json.JsonValueKind.Object)
                return 0;
            var self = e.TryGetProperty("anyOf", out _) ||
                       (e.TryGetProperty("type", out var t) && t.ValueKind == System.Text.Json.JsonValueKind.Array) ? 1 : 0;
            return self + e.EnumerateObject().Sum(p => CountUnions(p.Value));
        }
    }
}
