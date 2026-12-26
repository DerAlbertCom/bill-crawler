using BillCrawler.Infrastructure.Portals.YouTube;

namespace BillCrawler.Tests.Infrastructure;

public class YouTubeCrawlerTests
{
    private static readonly DateOnly Today = new(2026, 12, 26);

    // Shape of the timelineview/submit answer for a clicked row (ids made up).
    private const string Details = """
        )]}'
        {"srp":[[676,"token"],null,[[["Item"],["Price (EUR)"]],[["YouTube Premium",null,20]],
          [[5096,1,"Download tax invoice",null,0,null,"/payments/apis-secure/doc/u/0/trs?doc\u003dabc%3D%3D\u0026req\u003dxyz%3D%3D"]],
          [["Date",null,26],["Time",null,26],["Saturday, May 3, 2025",null,20],["11:52 AM",null,20]],
          [["Status",null,26],["Completed",null,20]],
          [["Transaction id",null,26],["YTR.AAAA-BBBB-CCCC-DDDD-16",null,20]]]],"rch":[]}
        """;

    [Fact]
    public void Reads_a_payment_from_the_widget_answer() =>
        YouTubeCrawler.ParsePayment(Details).Should().Be(new YouTubeCrawler.Payment(
            "YTR.AAAA-BBBB-CCCC-DDDD-16", new DateOnly(2025, 5, 3), "Completed",
            "/payments/apis-secure/doc/u/0/trs?doc=abc%3D%3D&req=xyz%3D%3D"));

    [Fact]
    public void A_payment_without_invoice_has_no_path() =>
        YouTubeCrawler.ParsePayment(""")]}' {"srp":[["Status",null],["Declined"]]}""")
            .Should().Be(new YouTubeCrawler.Payment(null, null, "Declined", null));

    [Theory]
    [InlineData("YouTube\nDec 3 · Premium Lite\n-€7.99", true)]
    [InlineData("YouTube\nJul 3 · YouTube Premium\n-€12.99", true)]
    [InlineData("YouTube\nJul 3 · Some movie\n-€3.99", false)]
    [InlineData("Google Play\nJul 3 · Game Premium\n-€3.99", false)]
    public void Takes_only_youtube_premium(string row, bool expected) =>
        YouTubeCrawler.IsPremium(row).Should().Be(expected);

    [Theory]
    [InlineData("YouTube\nDec 3 · Premium Lite\n-€7.99", "2026-12-03")]
    [InlineData("YouTube\nDec 3, 2025 · YouTube Premium\n-€12.99", "2025-12-03")]
    [InlineData("YouTube\nDec 30 · Premium Lite\n-€7.99", "2025-12-30")]
    public void Reads_the_row_date(string row, string expected) =>
        YouTubeCrawler.RowDate(row, Today).Should().Be(DateOnly.Parse(expected, System.Globalization.CultureInfo.InvariantCulture));

    [Fact]
    public void A_row_without_date_gives_null() => YouTubeCrawler.RowDate("YouTube\nPending · Premium Lite", Today).Should().BeNull();

    [Theory]
    [InlineData("attachment;filename=\"5439-45.pdf\";filename*=UTF-8''5439-45.pdf", "5439-45.pdf")]
    [InlineData(null, null)]
    public void Reads_the_file_name(string? disposition, string? expected) =>
        YouTubeCrawler.FileNameFrom(disposition).Should().Be(expected);

    [Theory]
    [InlineData("https://accounts.google.com/v3/signin/identifier?continue=x", GoogleLogin.Step.Email)]
    [InlineData("https://accounts.google.com/v3/signin/challenge/pwd?TL=x", GoogleLogin.Step.Password)]
    [InlineData("https://accounts.google.com/v3/signin/challenge/sk/webauthn", GoogleLogin.Step.OtherMethod)]
    [InlineData("https://accounts.google.com/v3/signin/challenge/selection", GoogleLogin.Step.ChooseMethod)]
    [InlineData("https://accounts.google.com/v3/signin/challenge/totp?cid=4", GoogleLogin.Step.Code)]
    [InlineData("https://accounts.google.com/v3/signin/rejected?rrk=46", GoogleLogin.Step.Rejected)]
    [InlineData("https://accounts.youtube.com/accounts/SetSID", GoogleLogin.Step.Unknown)]
    public void Knows_the_google_login_pages(string url, GoogleLogin.Step expected) =>
        GoogleLogin.StepOf(new Uri(url)).Should().Be(expected);
}
