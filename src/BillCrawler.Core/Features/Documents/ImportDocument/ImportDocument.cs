using BillCrawler.Core.Shared.Storage;

namespace BillCrawler.Core.Features.Documents.ImportDocument;

/// <summary>Slice: add a local file (PDF, scan, saved mail) by hand, e.g. to learn a template from it.</summary>
public static class ImportDocument
{
    public sealed record Command(string FileName, string ContentType, byte[] Content, string? Sender);

    public sealed class Handler(IDocumentStore store) : IHandler
    {
        public async Task<CollectedDocument> HandleAsync(Command command, CancellationToken ct)
        {
            var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(command.Content));
            var source = new SourceInfo("import", hash, command.Sender, command.FileName, DateTimeOffset.UtcNow);
            if (store.Exists(source))
                throw new InvalidOperationException($"'{command.FileName}' was already imported.");
            var saved = await store.SaveAsync(source, [new IncomingFile(command.FileName, command.ContentType, command.Content)], ct);
            return saved[0];
        }
    }

    public static string ContentTypeFor(string fileName) => Path.GetExtension(fileName).ToLowerInvariant() switch
    {
        ".pdf" => "application/pdf",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".tif" or ".tiff" => "image/tiff",
        ".webp" => "image/webp",
        ".xml" => "application/xml",
        ".html" or ".htm" => "text/html",
        ".txt" => "text/plain",
        _ => "application/octet-stream",
    };
}
