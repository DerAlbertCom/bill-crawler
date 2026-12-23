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
    public void The_template_s_document_type_goes_into_the_result()
    {
        Assert.Null(TemplateEngine.Parse(Template(), Invoice).Invoice.DocumentType);

        var statement = Template();
        statement.DocumentType = BillCrawler.Core.Shared.Storage.DocumentType.Statement;
        Assert.Equal(BillCrawler.Core.Shared.Storage.DocumentType.Statement, TemplateEngine.Parse(statement, Invoice).Invoice.DocumentType);
    }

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

    /// <summary>Matches on the same vendor anchors with more of them, but reads another layout's labels.</summary>
    private static ParsingTemplate OtherLayout()
    {
        var other = Template();
        other.Id = "muster-telekom-neu";
        other.Match = new TemplateMatch { RequiredText = ["Muster Telekom GmbH", "DE123456789", "Rechnung"], SenderDomains = ["muster-telekom.de"] };
        other.Fields.GrossAmount = new FieldRule { Pattern = @"Von dir bezahlt\s+(?<value>[\d.,]+)", Type = FieldType.Decimal, Culture = "de-DE" };
        return other;
    }

    [Fact]
    public void ParseBest_falls_back_to_a_lower_ranked_template_that_reads_the_required_fields()
    {
        var attempt = TemplateEngine.ParseBest([OtherLayout(), Template()], Invoice, "rechnung@muster-telekom.de");

        Assert.NotNull(attempt);
        Assert.Equal("muster-telekom", attempt.Template.Id);
        Assert.Equal(0, attempt.RequiredMissing);
        Assert.Equal(1499.40m, attempt.Result.Invoice.GrossAmount);
        Assert.Equal(["muster-telekom-neu", "muster-telekom"], attempt.Candidates.Select(c => c.Id));
    }

    [Fact]
    public void ParseBest_keeps_the_best_ranked_template_when_it_reads_the_required_fields()
    {
        var other = OtherLayout();
        other.Fields.GrossAmount = Template().Fields.GrossAmount;

        Assert.Equal("muster-telekom-neu", TemplateEngine.ParseBest([Template(), other], Invoice, "rechnung@muster-telekom.de")?.Template.Id);
    }

    [Fact]
    public void ParseBest_returns_the_template_with_the_fewest_missing_required_fields_when_none_fits()
    {
        var oneMissing = Template();
        oneMissing.Fields.GrossAmount = new FieldRule { Pattern = @"Endbetrag\s+(?<value>[\d.,]+)", Type = FieldType.Decimal };
        var twoMissing = OtherLayout();
        twoMissing.Fields.InvoiceNumber = new FieldRule { Pattern = @"Belegnummer:\s*(?<value>\S+)" };

        var attempt = TemplateEngine.ParseBest([twoMissing, oneMissing], Invoice, "rechnung@muster-telekom.de");

        Assert.Equal("muster-telekom", attempt?.Template.Id);
        Assert.Equal(1, attempt?.RequiredMissing);
    }

    [Fact]
    public void ParseBest_returns_null_when_no_template_matches() =>
        Assert.Null(TemplateEngine.ParseBest([Template()], Invoice, "rechnung@andere.de"));

    [Fact]
    public void Parse_reads_the_vendor_from_the_text_when_the_template_has_a_vendor_rule()
    {
        var template = Template();
        template.VendorName = "PayPal";
        template.Fields.VendorName = new FieldRule { Pattern = @"^(?<value>.+?) · Hauptstraße" };

        var result = TemplateEngine.Parse(template, Invoice);

        Assert.Equal("Muster Telekom GmbH", result.Invoice.VendorName);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void Parse_falls_back_to_the_template_vendor_when_the_vendor_rule_misses()
    {
        var template = Template();
        template.Fields.VendorName = new FieldRule { Pattern = @"Händler (?<value>.+)$" };

        var result = TemplateEngine.Parse(template, Invoice);

        Assert.Equal("Muster Telekom GmbH", result.Invoice.VendorName);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void Parse_accepts_an_invoice_without_a_number()
    {
        var template = Template();
        template.Fields.InvoiceNumber = null;

        var result = TemplateEngine.Parse(template, Invoice);

        Assert.Equal(0, result.RequiredMissing);
        Assert.Null(result.Invoice.InvoiceNumber);
    }

    [Fact]
    public void ParseBest_prefers_a_template_that_also_reads_the_invoice_number()
    {
        var noNumber = OtherLayout();
        noNumber.Fields.GrossAmount = Template().Fields.GrossAmount;
        noNumber.Fields.InvoiceNumber = new FieldRule { Pattern = @"Belegnummer:\s*(?<value>\S+)" };

        var attempt = TemplateEngine.ParseBest([noNumber, Template()], Invoice, "rechnung@muster-telekom.de");

        Assert.Equal("muster-telekom", attempt?.Template.Id);
    }
}
