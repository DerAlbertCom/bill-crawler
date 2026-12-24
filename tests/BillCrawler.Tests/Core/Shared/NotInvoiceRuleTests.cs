using BillCrawler.Core.Shared.Classification;
using BillCrawler.Core.Shared.Storage;

namespace BillCrawler.Tests.Core.Shared;

public class NotInvoiceRuleTests
{
    private static SourceInfo Mail(string sender, string subject = "Die AfD will viel") =>
        new("mail", "id-1", sender, subject, DateTimeOffset.Parse("2026-12-11T08:00:00Z"));

    private static NotInvoiceRule Rule(string? sender = null, string? domain = null, string? subject = null) =>
        new("r", sender, domain, subject, DateTimeOffset.UnixEpoch, null);

    [Fact]
    public void Sender_matches_the_exact_address_ignoring_case()
    {
        Rule(sender: "LageAmMorgen@angebote.spiegel.de").Matches(Mail("lageammorgen@angebote.spiegel.de")).Should().BeTrue();
        Rule(sender: "lageammorgen@angebote.spiegel.de").Matches(Mail("abo@spiegel.de")).Should().BeFalse();
    }

    [Theory]
    [InlineData("spiegel.de", "lageammorgen@angebote.spiegel.de", true)]
    [InlineData("angebote.spiegel.de", "lageammorgen@angebote.spiegel.de", true)]
    [InlineData("@spiegel.de", "abo@spiegel.de", true)]
    [InlineData("spiegel.de", "x@notspiegel.de", false)]
    [InlineData("angebote.spiegel.de", "abo@spiegel.de", false)]
    public void Domain_matches_the_domain_and_its_subdomains(string domain, string sender, bool expected) =>
        Rule(domain: domain).Matches(Mail(sender)).Should().Be(expected);

    [Fact]
    public void All_conditions_must_match()
    {
        var rule = Rule(sender: "noreply@ups.com", subject: "Quittung für Paket");
        rule.Matches(Mail("noreply@ups.com", "Quittung für Paket bei UPS Access Point")).Should().BeTrue();
        rule.Matches(Mail("noreply@ups.com", "Ihre Rechnung von UPS")).Should().BeFalse();
    }

    [Fact]
    public void A_rule_without_conditions_matches_nothing() =>
        Rule().Matches(Mail("a@b.de")).Should().BeFalse();

    [Fact]
    public void Id_is_readable_and_stable() =>
        NotInvoiceRule.IdFor("promotion5@amazon.de", null, "Steuerinformationen").Should().Be("from-promotion5-amazon-de-subject-steuerinformationen");
}
