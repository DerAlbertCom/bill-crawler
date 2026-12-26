using BillCrawler.Core.Shared.Storage;

namespace BillCrawler.Tests.Core;

public class PaymentReceiptMatcherTests
{
    private static readonly DateTimeOffset Day = new(2026, 7, 20, 0, 24, 0, TimeSpan.Zero);

    [Fact]
    public void Joins_a_PayPal_receipt_into_the_merchants_invoice_of_the_same_payment()
    {
        var paddle = Entry("paddle", "help@paddle.com", "Paddle.com Market Ltd", 65.55m, "USD", Day);
        var paypal = Entry("paypal", "service@paypal.de", "Paddle.net", 65.55m, "USD", Day.AddMinutes(1));

        var pair = PaymentReceiptMatcher.Match([paddle, paypal]).Should().ContainSingle().Subject;

        pair.Receipt.Should().Be(paypal.Source);
        pair.Invoice.Should().Be(paddle.Source);
    }

    [Theory]
    [InlineData("YouTube", "Google", true)]
    [InlineData("Google Commerce Limited", "Google", true)]
    [InlineData("YouTube", "Paddle.net", false)]
    public void Joins_a_PayPal_receipt_for_Google_into_the_YouTube_invoice(string vendor, string paidTo, bool joined)
    {
        var youtube = Entry("yt", "portal@youtube.com", vendor, 7.99m, "EUR", Day);
        var paypal = Entry("paypal", "service@paypal.de", paidTo, 7.99m, "EUR", Day.AddHours(10));

        PaymentReceiptMatcher.Match([youtube, paypal]).Should().HaveCount(joined ? 1 : 0);
    }

    [Theory]
    [InlineData("portal@spiegel.de", "SPIEGEL-Verlag Rudolf Augstein GmbH & Co. KG", "SPIEGEL-Verlag Rudol...")]
    [InlineData("portal@ksta.de", "M. DuMont Schauberg Expedition der Kölnischen Zeitung GmbH & Co. KG", "M. DuMont Schauberg...")]
    public void Joins_a_PayPal_receipt_with_a_cut_off_merchant_name(string sender, string vendor, string paidTo)
    {
        var invoice = Entry("inv", sender, vendor, 14.36m, "EUR", Day);
        var paypal = Entry("paypal", "service@paypal.de", paidTo, 14.36m, "EUR", Day.AddHours(2));

        PaymentReceiptMatcher.Match([invoice, paypal]).Should().ContainSingle().Which.Invoice.Should().Be(invoice.Source);
    }

    [Theory]
    [InlineData(65.56, "USD", 0, "help@paddle.com")] // other amount
    [InlineData(65.55, "EUR", 0, "help@paddle.com")] // other currency
    [InlineData(65.55, "USD", 5, "help@paddle.com")] // too far apart
    [InlineData(65.55, "USD", 0, "billing@sizzy.co")] // other merchant
    public void Leaves_receipts_alone_that_do_not_fit(decimal gross, string currency, int daysLater, string sender)
    {
        var invoice = Entry("inv", sender, null, gross, currency, Day.AddDays(daysLater));
        var paypal = Entry("paypal", "service@paypal.de", "Paddle.net", 65.55m, "USD", Day);

        PaymentReceiptMatcher.Match([invoice, paypal]).Should().BeEmpty();
    }

    [Fact]
    public void Each_invoice_takes_one_receipt_and_joined_ones_stay()
    {
        var invoice = Entry("inv", "help@paddle.com", null, 10m, "USD", Day);
        var joined = Entry("p1", "service@paypal.de", "Paddle.net", 10m, "USD", Day) with
        {
            Source = new SourceInfo("mail", "p1", "service@paypal.de", null, Day, JoinedTo: "mail:inv"),
        };
        var second = Entry("p2", "service@paypal.de", "Paddle.net", 10m, "USD", Day);

        PaymentReceiptMatcher.Match([invoice, joined, second]).Should().BeEmpty();
    }

    [Theory]
    [InlineData("Paddle.net", new[] { "paddle" })]
    [InlineData("Hetzner Online GmbH", new[] { "hetzner" })]
    [InlineData(null, new string[0])]
    public void Merchant_words_skip_legal_forms_and_domains(string? name, string[] expected) =>
        PaymentReceiptMatcher.MerchantWords(name).Should().Equal(expected);

    private static PaymentReceiptMatcher.Entry Entry(string id, string sender, string? vendor, decimal gross, string currency, DateTimeOffset received) =>
        new(new SourceInfo("mail", id, sender, null, received),
            new InvoiceData { VendorName = vendor, GrossAmount = gross, Currency = currency, InvoiceDate = DateOnly.FromDateTime(received.UtcDateTime) });
}
