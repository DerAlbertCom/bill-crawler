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
        await store.SaveAsync(mail, [new IncomingFile("message.mail.html", "text/html", "<p>hi</p>"u8.ToArray())]);

        var added = await store.AddFilesAsync(mail, [new IncomingFile("rechnung.pdf", "application/pdf", "%PDF-1.7"u8.ToArray(), "portal:congstar:42")]);

        var all = await store.ListAsync().ToListAsync();
        Assert.Equal(2, all.Count);
        Assert.All(all, d => Assert.Equal(SourceInfo.GroupIdOf(mail), SourceInfo.GroupIdOf(d.Source)));
        var pdf = Assert.Single(all, d => d.Kind == DocumentKind.Pdf);
        Assert.Equal("portal:congstar:42", pdf.Origin);
        Assert.Equal(added[0].Id, pdf.Id);
        Assert.Null(all.Single(d => d.Kind == DocumentKind.MailBody).Origin);
    }
}
