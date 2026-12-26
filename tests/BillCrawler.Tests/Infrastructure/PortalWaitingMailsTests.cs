using BillCrawler.Core.Shared.Storage;
using BillCrawler.Infrastructure.Portals;
using BillCrawler.Infrastructure.Portals.EasyPark;
using BillCrawler.Infrastructure.Portals.Tesla;
using BillCrawler.Infrastructure.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace BillCrawler.Tests.Infrastructure;

public sealed class PortalWaitingMailsTests : IDisposable
{
    private static readonly DateTimeOffset Received = new(2026, 1, 25, 3, 42, 37, TimeSpan.Zero);

    private readonly string _root = Directory.CreateTempSubdirectory("bill-crawler-tests-").FullName;
    private readonly FileSystemDocumentStore _store;
    private readonly PlaywrightPortalRunner _runner;

    public PortalWaitingMailsTests()
    {
        var options = Options.Create(new StorageOptions { DataDirectory = _root });
        _store = new FileSystemDocumentStore(options);
        _runner = new PlaywrightPortalRunner(
            [new EasyParkCrawler(_store, NullLogger<EasyParkCrawler>.Instance), new TeslaCrawler(_store, NullLogger<TeslaCrawler>.Instance)],
            _store, new ConfigurationBuilder().Build(), options, NullLogger<PlaywrightPortalRunner>.Instance);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task A_second_mail_about_a_stored_receipt_is_not_waiting()
    {
        var first = await SaveMailAsync("first", "no-reply@easypark.net", Received, ReceiptLink("1001"));
        await SaveMailAsync("copy", "no-reply@easypark.net", Received.AddSeconds(10), ReceiptLink("1001"));
        await SaveMailAsync("other", "no-reply@easypark.net", Received.AddDays(1), ReceiptLink("1002"));
        await _store.AddFilesAsync(first, [new IncomingFile("EasyPark_1001.pdf", "application/pdf", "%PDF-1.7"u8.ToArray(), "portal:easypark:1001")],
            TestContext.Current.CancellationToken);

        (await WaitingAsync("easypark")).Should().Equal("other");
    }

    [Fact]
    public async Task Mails_without_a_stored_receipt_or_a_link_are_waiting()
    {
        await SaveMailAsync("receipt", "no-reply@easypark.net", Received, ReceiptLink("1001"));
        await SaveMailAsync("no-link", "no-reply@easypark.net", Received.AddDays(1), "<p>hi</p>");

        (await WaitingAsync("easypark")).Should().Equal("receipt", "no-link");
    }

    [Fact]
    public async Task Mails_of_a_portal_that_stores_invoices_apart_are_never_waiting()
    {
        await SaveMailAsync("subscription", "noreply@tesla.com", Received, "<p>Sie haben Premium-Konnektivität abonniert</p>");

        (await WaitingAsync("tesla")).Should().BeEmpty();
    }

    private static string ReceiptLink(string billing) =>
        $"""<a href="https://epic-api.easyparksystem.net/rest/resources/billinginfos/{billing}/43cfb30a-6240-4ae4-b596-63a0fc323378/receipt.pdf">Beleg herunterladen</a>""";

    private async Task<SourceInfo> SaveMailAsync(string id, string sender, DateTimeOffset received, string html)
    {
        var mail = new SourceInfo("mail", id, sender, "Subject", received);
        await _store.SaveAsync(mail, [new IncomingFile("message.mail.html", "text/html", System.Text.Encoding.UTF8.GetBytes(html))],
            TestContext.Current.CancellationToken);
        return mail;
    }

    private async Task<IEnumerable<string>> WaitingAsync(string portal)
    {
        var documents = await _store.ListAsync(TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken);
        return (await _runner.MailsWaitingForInvoiceAsync(portal, documents, TestContext.Current.CancellationToken)).Select(m => m.SourceId);
    }
}
