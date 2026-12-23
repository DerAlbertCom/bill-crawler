using System.Text.Json;
using BillCrawler.Core.Features.Mail;
using BillCrawler.Core.Shared.Storage;
using BillCrawler.Infrastructure.Mail;
using Microsoft.Extensions.Options;

namespace BillCrawler.Infrastructure.Storage;

/// <summary>Keeps how far a mailbox has been scanned in <c>{data}/state/mail-fetch.{mailbox}.json</c>.</summary>
public sealed class FileSystemMailFetchStateStore(IOptions<StorageOptions> options, IOptions<GraphMailOptions> mail) : IMailFetchStateStore
{
    private string FilePath => Path.Combine(options.Value.ResolvedDataDirectory, "state", $"mail-fetch.{mail.Value.MailboxKey}.json");

    public async Task<MailFetchState?> GetAsync(CancellationToken ct = default)
    {
        if (!File.Exists(FilePath))
            return null;
        await using var stream = File.OpenRead(FilePath);
        return await JsonSerializer.DeserializeAsync<MailFetchState>(stream, FileSystemDocumentStore.Json, ct);
    }

    public async Task SaveAsync(MailFetchState state, CancellationToken ct = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var temp = FilePath + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(state, FileSystemDocumentStore.Json), ct);
        File.Move(temp, FilePath, overwrite: true);
    }
}

/// <summary>
/// An exclusive lock on <c>{data}/state/mail-fetch.{mailbox}.lock</c>. The OS drops it when the process ends,
/// so a crashed fetch never blocks the next one.
/// </summary>
public sealed class FileSystemMailFetchLock(IOptions<StorageOptions> options, IOptions<GraphMailOptions> mail) : IMailFetchLock
{
    public IDisposable? TryAcquire()
    {
        var path = Path.Combine(options.Value.ResolvedDataDirectory, "state", $"mail-fetch.{mail.Value.MailboxKey}.lock");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            return null;
        }
    }
}
