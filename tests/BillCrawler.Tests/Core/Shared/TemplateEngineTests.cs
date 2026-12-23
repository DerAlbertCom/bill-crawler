using System.Globalization;
using BillCrawler.Core.Shared.Templates;
using BillCrawler.Core.Shared.Text;

namespace BillCrawler.Tests.Core.Shared;

public class TemplateEngineTests
{
    private static readonly string Invoice = TextNormalizer.Normalize("""
        Muster Telekom GmbH · Hauptstraße 1 · 10115 Berlin
        USt-IdNr. DE123456789

        Rechnung
        Rechnungsnummer:   RE-2026-000123
        Rechnungsdatum:    15.11.2026
        Kundennummer:      K-998877
        Zahlbar bis:       29.11.2026

        Zwischensumme      10,00 €
        Zwischensumme      1.250,00 €
        Nettobetrag        1.260,00 €
        zzgl. 19 % USt     239,40 €
        Gesamtbetrag       1.499,40 €
        """);

    private static ParsingTemplate Template() => new()
    {
        Id = "muster-telekom",
        VendorName = "Muster Telekom GmbH",
        Match = new TemplateMatch { RequiredText = ["Muster Telekom GmbH", "DE123456789"], SenderDomains = ["muster-telekom.de"] },
        Fields = new TemplateFields
        {
            InvoiceNumber = new FieldRule { Pattern = @"Rechnungsnummer:\s*(?<value>[A-Z0-9-]+)" },
            InvoiceDate = new FieldRule { Pattern = @"Rechnungsdatum:\s*(?<value>\d{2}\.\d{2}\.\d{4})", Type = FieldType.Date, DateFormat = "dd.MM.yyyy" },
            DueDate = new FieldRule { Pattern = @"Zahlbar bis:\s*(?<value>\d{2}\.\d{2}\.\d{4})", Type = FieldType.Date, DateFormat = "dd.MM.yyyy" },
            NetAmount = new FieldRule { Pattern = @"Nettobetrag\s+(?<value>[\d.,]+)", Type = FieldType.Decimal, Culture = "de-DE" },
            TaxAmount = new FieldRule { Pattern = @"USt\s+(?<value>[\d.,]+)", Type = FieldType.Decimal, Culture = "de-DE" },
            GrossAmount = new FieldRule { Pattern = @"Gesamtbetrag\s+(?<value>[\d.,]+)", Type = FieldType.Decimal, Culture = "de-DE" },
            Currency = new FieldRule { Constant = "eur" },
            CustomerNumber = new FieldRule { Pattern = @"Kundennummer:\s*(?<value>\S+)" },
        },
    };

    [Fact]
    public void Parse_reads_all_fields()
    {
        var result = TemplateEngine.Parse(Template(), Invoice);

        Assert.Empty(result.Errors);
        var inv = result.Invoice;
        Assert.Equal("RE-2026-000123", inv.InvoiceNumber);
        Assert.Equal(new DateOnly(2026, 11, 15), inv.InvoiceDate);
        Assert.Equal(new DateOnly(2026, 11, 29), inv.DueDate);
        Assert.Equal(1260.00m, inv.NetAmount);
        Assert.Equal(239.40m, inv.TaxAmount);
        Assert.Equal(1499.40m, inv.GrossAmount);
        Assert.Equal("EUR", inv.Currency);
        Assert.Equal("K-998877", inv.CustomerNumber);
    }

    [Fact]
    public void Pick_last_uses_the_last_match()
    {
        var rule = new FieldRule { Pattern = @"Zwischensumme\s+(?<value>[\d.,]+)", Type = FieldType.Decimal, Culture = "de-DE", Pick = FieldPick.Last };
        Assert.Equal(1250.00m, TemplateEngine.ParseField("x", rule, Invoice).Value);
        Assert.Equal(10.00m, TemplateEngine.ParseField("x", new FieldRule { Pattern = rule.Pattern, Type = FieldType.Decimal, Culture = "de-DE" }, Invoice).Value);
    }

    [Theory]
    [InlineData("muster-telekom.de", true)]
    [InlineData("rechnung.muster-telekom.de", true)]
    [InlineData("evil-muster-telekom.de", false)]
    [InlineData(null, false)]
    public void Matches_checks_sender_domain(string? domain, bool expected) =>
        Assert.Equal(expected, TemplateEngine.Matches(Template(), Invoice, domain is null ? null : $"rechnung@{domain}"));

    [Fact]
    public void Matches_requires_all_anchor_texts()
    {
        var template = Template();
        template.Match.SenderDomains.Clear();
        Assert.True(TemplateEngine.Matches(template, Invoice, null));
        template.Match.RequiredText.Add("Gibt es nicht");
        Assert.False(TemplateEngine.Matches(template, Invoice, null));
    }

    [Fact]
    public void Template_without_anchors_never_matches() =>
        Assert.False(TemplateEngine.Matches(new ParsingTemplate(), Invoice, null));

    [Fact]
    public void Missing_required_rule_is_an_error()
    {
        var template = Template();
        template.Fields.GrossAmount = null;
        Assert.Contains(TemplateEngine.Parse(template, Invoice).Errors, e => e.Field == "GrossAmount");
    }

    [Theory]
    [InlineData(@"Rechnungsnummer:\s*([A-Z0-9-]+)", "named group")]
    [InlineData(@"Rechnungsnummer:\s*(?<value>[A-Z0-9-+)", "invalid pattern")]
    [InlineData(@"Gibt es nicht (?<value>\d+)", "did not match")]
    public void Bad_patterns_are_reported(string pattern, string expectedError) =>
        Assert.Contains(expectedError, TemplateEngine.ParseField("x", new FieldRule { Pattern = pattern }, Invoice).Error);

    [Fact]
    public void Catastrophic_backtracking_times_out()
    {
        var result = TemplateEngine.ParseField("x", new FieldRule { Pattern = @"^(?<value>(a+)+)$" }, new string('a', 40) + "!");
        Assert.NotNull(result.Error);
    }

    [Theory]
    [InlineData("1.234,56 €", "de-DE", "1234.56")]
    [InlineData("-12,00", "de-DE", "-12.00")]
    [InlineData("12,00-", "de-DE", "-12.00")]
    [InlineData("EUR 1,234.56", "en-US", "1234.56")]
    public void TryParseAmount_handles_cultures_and_signs(string raw, string culture, string expected)
    {
        Assert.True(TemplateEngine.TryParseAmount(raw, CultureInfo.GetCultureInfo(culture), out var amount));
        Assert.Equal(decimal.Parse(expected, CultureInfo.InvariantCulture), amount);
    }

    [Fact]
    public void FindTemplate_prefers_the_more_specific_template()
    {
        var generic = Template();
        generic.Id = "generic";
        generic.Match = new TemplateMatch { RequiredText = ["Muster Telekom GmbH"] };
        var specific = Template();

        Assert.Equal("muster-telekom", TemplateEngine.FindTemplate([generic, specific], Invoice, "rechnung@muster-telekom.de")?.Id);
    }
}
