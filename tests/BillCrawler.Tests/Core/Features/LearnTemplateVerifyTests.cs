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

    [Fact]
    public void Accepts_a_template_that_reproduces_the_values() =>
        Assert.Empty(LearnTemplate.Verify(Template(), Expected, Text, null));

    [Fact]
    public void Reports_a_value_mismatch()
    {
        var problems = LearnTemplate.Verify(Template(@"Datum\s+(?<value>\d+)"), Expected, Text, null);
        Assert.Contains(problems, p => p.StartsWith("fields.grossAmount produced \"1\""));
    }

    [Fact]
    public void Reports_anchor_text_missing_from_document()
    {
        var template = Template();
        template.Match.RequiredText = ["Andere Firma GmbH"];
        Assert.Contains(LearnTemplate.Verify(template, Expected, Text, null), p => p.Contains("does not appear"));
    }

    [Fact]
    public void Reports_required_values_the_ai_left_out()
    {
        var problems = LearnTemplate.Verify(Template(), Expected with { InvoiceNumber = null }, Text, null);
        Assert.Contains(problems, p => p.Contains("invoice.invoiceNumber is required"));
    }

    [Fact]
    public void Schema_is_valid_json() =>
        System.Text.Json.JsonDocument.Parse(LearnTemplatePrompt.Schema).Dispose();
}
