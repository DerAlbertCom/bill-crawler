using AwesomeAssertions;
using BillCrawler.Infrastructure.Portals.Leo;

namespace BillCrawler.Tests.Infrastructure;

public class LeoCrawlerTests
{
    // Shape of /api/v2/myleo/edit.php (ids made up).
    private const string Account = """
        <?xml version="1.0" encoding="UTF-8"?>
        <info logedon="true"><transactionlisting id="0" data="true"><objects>
          <transaction id="1002" netto="25.11" mwst="19"><amount>29.88</amount><date>1769209200</date><pending>0</pending><success>1</success></transaction>
          <transaction id="1003"><date>1769209200</date><pending>1</pending><success>0</success></transaction>
          <transaction id="1001"><date>1751320800</date><pending>0</pending><success>1</success></transaction>
        </objects></transactionlisting></info>
        """;

    [Fact]
    public void Reads_the_paid_bills_with_their_german_day() =>
        LeoCrawler.ParseBills(Account).Should().Equal(
            new LeoCrawler.LeoBill("1002", new DateTimeOffset(2026, 1, 24, 12, 0, 0, TimeSpan.FromHours(1))),
            new LeoCrawler.LeoBill("1001", new DateTimeOffset(2025, 7, 1, 12, 0, 0, TimeSpan.FromHours(2))));

    [Theory]
    [InlineData("<info logedon=\"true\"/>")]
    [InlineData("<html><p>no xml")]
    [InlineData("")]
    public void An_answer_without_a_payment_list_is_not_an_empty_list(string answer) => LeoCrawler.ParseBills(answer).Should().BeNull();

    [Theory]
    [InlineData("<info logedon=\"true\"><token>abc</token></info>", "abc")]
    [InlineData("<info logedon=\"false\"/>", null)]
    [InlineData("<info logedon=\"true\"/>", null)]
    [InlineData("", null)]
    public void Takes_the_token_only_from_a_logged_in_session(string answer, string? token) => LeoCrawler.ParseToken(answer).Should().Be(token);
}
