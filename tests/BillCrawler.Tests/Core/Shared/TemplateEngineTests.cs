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
        TemplateEngine.Parse(Template(), Invoice).Invoice.DocumentType.Should().BeNull();

        var statement = Template();
        statement.DocumentType = BillCrawler.Core.Shared.Storage.DocumentType.Statement;
        TemplateEngine.Parse(statement, Invoice).Invoice.DocumentType.Should().Be(BillCrawler.Core.Shared.Storage.DocumentType.Statement);
    }

    [Fact]
    public void Parse_reads_all_fields()
    {
        var result = TemplateEngine.Parse(Template(), Invoice);

        result.Errors.Should().BeEmpty();
        var inv = result.Invoice;
        inv.InvoiceNumber.Should().Be("RE-2026-000123");
        inv.InvoiceDate.Should().Be(new DateOnly(2026, 11, 15));
        inv.DueDate.Should().Be(new DateOnly(2026, 11, 29));
        inv.NetAmount.Should().Be(1260.00m);
        inv.TaxAmount.Should().Be(239.40m);
        inv.GrossAmount.Should().Be(1499.40m);
        inv.Currency.Should().Be("EUR");
        inv.CustomerNumber.Should().Be("K-998877");
    }

    [Fact]
    public void Pick_last_uses_the_last_match()
    {
        var rule = new FieldRule { Pattern = @"Zwischensumme\s+(?<value>[\d.,]+)", Type = FieldType.Decimal, Culture = "de-DE", Pick = FieldPick.Last };
        TemplateEngine.ParseField("x", rule, Invoice).Value.Should().Be(1250.00m);
        TemplateEngine.ParseField("x", new FieldRule { Pattern = rule.Pattern, Type = FieldType.Decimal, Culture = "de-DE" }, Invoice).Value.Should().Be(10.00m);
    }

    [Theory]
    [InlineData("muster-telekom.de", true)]
    [InlineData("rechnung.muster-telekom.de", true)]
    [InlineData("evil-muster-telekom.de", false)]
    [InlineData(null, false)]
    public void Matches_checks_sender_domain(string? domain, bool expected) =>
        TemplateEngine.Matches(Template(), Invoice, domain is null ? null : $"rechnung@{domain}").Should().Be(expected);

    [Fact]
    public void Matches_requires_all_anchor_texts()
    {
        var template = Template();
        template.Match.SenderDomains.Clear();
        TemplateEngine.Matches(template, Invoice, null).Should().BeTrue();
        template.Match.RequiredText.Add("Gibt es nicht");
        TemplateEngine.Matches(template, Invoice, null).Should().BeFalse();
    }

    [Fact]
    public void Template_without_anchors_never_matches() =>
        TemplateEngine.Matches(new ParsingTemplate(), Invoice, null).Should().BeFalse();

    [Fact]
    public void Missing_required_rule_is_an_error()
    {
        var template = Template();
        template.Fields.GrossAmount = null;
        TemplateEngine.Parse(template, Invoice).Errors.Should().Contain(e => e.Field == "GrossAmount");
    }

    [Theory]
    [InlineData(@"Rechnungsnummer:\s*([A-Z0-9-]+)", "named group")]
    [InlineData(@"Rechnungsnummer:\s*(?<value>[A-Z0-9-+)", "invalid pattern")]
    [InlineData(@"Gibt es nicht (?<value>\d+)", "did not match")]
    public void Bad_patterns_are_reported(string pattern, string expectedError) =>
        TemplateEngine.ParseField("x", new FieldRule { Pattern = pattern }, Invoice).Error.Should().Contain(expectedError);

    [Fact]
    public void Catastrophic_backtracking_times_out()
    {
        var result = TemplateEngine.ParseField("x", new FieldRule { Pattern = @"^(?<value>(a+)+)$" }, new string('a', 40) + "!");
        result.Error.Should().NotBeNull();
    }

    [Theory]
    [InlineData("1.234,56 €", "de-DE", "1234.56")]
    [InlineData("-12,00", "de-DE", "-12.00")]
    [InlineData("12,00-", "de-DE", "-12.00")]
    [InlineData("EUR 1,234.56", "en-US", "1234.56")]
    [InlineData("(32.45)", "en-US", "-32.45")]
    [InlineData("EUR (1,234.56)", "en-US", "-1234.56")]
    [InlineData("(12,00 €)", "de-DE", "-12.00")]
    [InlineData("4.77 (incl VAT)", "en-US", "4.77")]
    [InlineData("(VAT included) 4.77", "en-US", "4.77")]
    public void TryParseAmount_handles_cultures_and_signs(string raw, string culture, string expected)
    {
        TemplateEngine.TryParseAmount(raw, CultureInfo.GetCultureInfo(culture), out var amount).Should().BeTrue();
        amount.Should().Be(decimal.Parse(expected, CultureInfo.InvariantCulture));
    }

    [Fact]
    public void FindTemplate_prefers_the_more_specific_template()
    {
        var generic = Template();
        generic.Id = "generic";
        generic.Match = new TemplateMatch { RequiredText = ["Muster Telekom GmbH"] };
        var specific = Template();

        (TemplateEngine.FindTemplate([generic, specific], Invoice, "rechnung@muster-telekom.de")?.Id).Should().Be("muster-telekom");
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

        attempt.Should().NotBeNull();
        attempt.Template.Id.Should().Be("muster-telekom");
        attempt.RequiredMissing.Should().Be(0);
        attempt.Result.Invoice.GrossAmount.Should().Be(1499.40m);
        attempt.Candidates.Select(c => c.Id).Should().Equal("muster-telekom-neu", "muster-telekom");
    }

    [Fact]
    public void ParseBest_keeps_the_best_ranked_template_when_it_reads_the_required_fields()
    {
        var other = OtherLayout();
        other.Fields.GrossAmount = Template().Fields.GrossAmount;

        (TemplateEngine.ParseBest([Template(), other], Invoice, "rechnung@muster-telekom.de")?.Template.Id).Should().Be("muster-telekom-neu");
    }

    [Fact]
    public void ParseBest_returns_the_template_with_the_fewest_missing_required_fields_when_none_fits()
    {
        var oneMissing = Template();
        oneMissing.Fields.GrossAmount = new FieldRule { Pattern = @"Endbetrag\s+(?<value>[\d.,]+)", Type = FieldType.Decimal };
        var twoMissing = OtherLayout();
        twoMissing.Fields.InvoiceNumber = new FieldRule { Pattern = @"Belegnummer:\s*(?<value>\S+)" };

        var attempt = TemplateEngine.ParseBest([twoMissing, oneMissing], Invoice, "rechnung@muster-telekom.de");

        (attempt?.Template.Id).Should().Be("muster-telekom");
        (attempt?.RequiredMissing).Should().Be(1);
    }

    [Fact]
    public void ParseBest_returns_null_when_no_template_matches() =>
        TemplateEngine.ParseBest([Template()], Invoice, "rechnung@andere.de").Should().BeNull();

    [Fact]
    public void Parse_reads_the_vendor_from_the_text_when_the_template_has_a_vendor_rule()
    {
        var template = Template();
        template.VendorName = "PayPal";
        template.Fields.VendorName = new FieldRule { Pattern = @"^(?<value>.+?) · Hauptstraße" };

        var result = TemplateEngine.Parse(template, Invoice);

        result.Invoice.VendorName.Should().Be("Muster Telekom GmbH");
        result.Errors.Should().BeEmpty();
    }

    [Fact]
    public void Parse_falls_back_to_the_template_vendor_when_the_vendor_rule_misses()
    {
        var template = Template();
        template.Fields.VendorName = new FieldRule { Pattern = @"Händler (?<value>.+)$" };

        var result = TemplateEngine.Parse(template, Invoice);

        result.Invoice.VendorName.Should().Be("Muster Telekom GmbH");
        result.Errors.Should().BeEmpty();
    }

    [Fact]
    public void Parse_accepts_an_invoice_without_a_number()
    {
        var template = Template();
        template.Fields.InvoiceNumber = null;

        var result = TemplateEngine.Parse(template, Invoice);

        result.RequiredMissing.Should().Be(0);
        result.Invoice.InvoiceNumber.Should().BeNull();
    }

    [Fact]
    public void ParseBest_prefers_a_template_that_also_reads_the_invoice_number()
    {
        var noNumber = OtherLayout();
        noNumber.Fields.GrossAmount = Template().Fields.GrossAmount;
        noNumber.Fields.InvoiceNumber = new FieldRule { Pattern = @"Belegnummer:\s*(?<value>\S+)" };

        var attempt = TemplateEngine.ParseBest([noNumber, Template()], Invoice, "rechnung@muster-telekom.de");

        (attempt?.Template.Id).Should().Be("muster-telekom");
    }
}
