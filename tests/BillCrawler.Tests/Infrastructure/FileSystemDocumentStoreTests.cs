using BillCrawler.Core.Shared.Storage;
using BillCrawler.Infrastructure.Storage;
using Microsoft.Extensions.Options;

namespace BillCrawler.Tests.Infrastructure;

public sealed class FileSystemDocumentStoreTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("bill-crawler-tests-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task Added_files_join_the_item_and_keep_their_origin()
    {
        var store = new FileSystemDocumentStore(Options.Create(new StorageOptions { DataDirectory = _root }));
        var mail = new SourceInfo("mail", "<id@congstar.de>", "noreply@info.congstar.de", "Deine congstar Rechnung", new DateTimeOffset(2026, 12, 15, 7, 0, 0, TimeSpan.Zero));
        await store.SaveAsync(mail, [new IncomingFile("message.mail.html", "text/html", "<p>hi</p>"u8.ToArray())], TestContext.Current.CancellationToken);

        var added = await store.AddFilesAsync(mail, [new IncomingFile("rechnung.pdf", "application/pdf", "%PDF-1.7"u8.ToArray(), "portal:congstar:42")], TestContext.Current.CancellationToken);

        var all = await store.ListAsync(TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken);
        all.Count.Should().Be(2);
        all.Should().AllSatisfy(d => SourceInfo.GroupIdOf(d.Source).Should().Be(SourceInfo.GroupIdOf(mail)));
        var pdf = all.Should().ContainSingle(d => d.Kind == DocumentKind.Pdf).Subject;
        pdf.Origin.Should().Be("portal:congstar:42");
        pdf.Id.Should().Be(added[0].Id);
        all.Single(d => d.Kind == DocumentKind.MailBody).Origin.Should().BeNull();
    }
}
