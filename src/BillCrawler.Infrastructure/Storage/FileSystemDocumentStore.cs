using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using BillCrawler.Core.Shared.Storage;
using Microsoft.Extensions.Options;

namespace BillCrawler.Infrastructure.Storage;

/// <summary>
/// Stores documents on disk:
/// <c>{data}/documents/{yyyy}/{MM}/{yyyyMMdd}_{sender}_{hash}/</c> with one <c>meta.json</c> per folder
/// and one <c>{file}.result.json</c> per processed document.
/// </summary>
public sealed class FileSystemDocumentStore(IOptions<StorageOptions> options) : IDocumentStore
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private string DocumentsRoot => Path.Combine(options.Value.ResolvedDataDirectory, "documents");

    public bool Exists(SourceInfo source) => Directory.Exists(FolderFor(source));

    public async Task<IReadOnlyList<CollectedDocument>> SaveAsync(SourceInfo source, IReadOnlyList<IncomingFile> files, CancellationToken ct = default)
    {
        var folder = FolderFor(source);
        Directory.CreateDirectory(folder);
        var folderId = Path.GetFileName(folder);
        var result = new List<CollectedDocument>();
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var file in files)
        {
            var name = UniqueName(SafeFileName(file.FileName), usedNames);
            await File.WriteAllBytesAsync(Path.Combine(folder, name), file.Content, ct);
            result.Add(new CollectedDocument(
                Id: $"{folderId}/{name}",
                FilePath: Path.Combine(folder, name),
                FileName: name,
                ContentType: file.ContentType,
                Kind: name.EndsWith(".mail.html", StringComparison.OrdinalIgnoreCase)
                    ? DocumentKind.MailBody
                    : CollectedDocument.KindFromFileName(name, file.ContentType),
                Source: source));
        }

        var meta = new FolderMeta(source, result.Select(d => new FileMeta(d.FileName, d.ContentType, d.Kind)).ToList());
        await File.WriteAllTextAsync(Path.Combine(folder, "meta.json"), JsonSerializer.Serialize(meta, Json), ct);
        return result;
    }

    public async IAsyncEnumerable<CollectedDocument> ListAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        if (!Directory.Exists(DocumentsRoot))
            yield break;

        foreach (var metaPath in Directory.EnumerateFiles(DocumentsRoot, "meta.json", SearchOption.AllDirectories).Order())
        {
            ct.ThrowIfCancellationRequested();
            foreach (var doc in await ReadFolderAsync(Path.GetDirectoryName(metaPath)!, ct))
                yield return doc;
        }
    }

    public async Task<CollectedDocument?> GetAsync(string id, CancellationToken ct = default)
    {
        var parts = id.Split('/', 2);
        if (parts.Length != 2 || parts.Any(p => p.Contains("..") || p.Contains(Path.DirectorySeparatorChar)))
            return null;
        var folderName = parts[0];
        // Folder names start with yyyyMMdd, which gives the year/month sub folders.
        if (folderName.Length < 8)
            return null;
        var folder = Path.Combine(DocumentsRoot, folderName[..4], folderName[4..6], folderName);
        if (!Directory.Exists(folder))
            return null;
        return (await ReadFolderAsync(folder, ct)).FirstOrDefault(d => d.FileName == parts[1]);
    }

    public Task SaveResultAsync(CollectedDocument document, ProcessingResult result, CancellationToken ct = default) =>
        File.WriteAllTextAsync(document.FilePath + ".result.json", JsonSerializer.Serialize(result, Json), ct);

    public async Task<ProcessingResult?> GetResultAsync(CollectedDocument document, CancellationToken ct = default)
    {
        var path = document.FilePath + ".result.json";
        if (!File.Exists(path))
            return null;
        await using var stream = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<ProcessingResult>(stream, Json, ct);
    }

    private async Task<IReadOnlyList<CollectedDocument>> ReadFolderAsync(string folder, CancellationToken ct)
    {
        var metaPath = Path.Combine(folder, "meta.json");
        if (!File.Exists(metaPath))
            return [];
        await using var stream = File.OpenRead(metaPath);
        var meta = await JsonSerializer.DeserializeAsync<FolderMeta>(stream, Json, ct);
        if (meta is null)
            return [];
        var folderId = Path.GetFileName(folder);
        return meta.Files
            .Select(f => new CollectedDocument($"{folderId}/{f.FileName}", Path.Combine(folder, f.FileName), f.FileName, f.ContentType, f.Kind, meta.Source))
            .ToList();
    }

    private string FolderFor(SourceInfo source)
    {
        var date = (source.ReceivedAt ?? DateTimeOffset.UnixEpoch).ToUniversalTime();
        var sender = SenderSlug(source.Sender);
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{source.SourceType}|{source.SourceId}")))[..12];
        return Path.Combine(DocumentsRoot, date.ToString("yyyy"), date.ToString("MM"), $"{date:yyyyMMdd}_{sender}_{hash}");
    }

    private static string SenderSlug(string? sender)
    {
        if (string.IsNullOrWhiteSpace(sender))
            return "unknown";
        var at = sender.LastIndexOf('@');
        var domain = at >= 0 ? sender[(at + 1)..] : sender;
        var slug = new string(domain.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' ? c : '-').ToArray());
        return slug.Length > 40 ? slug[..40] : slug;
    }

    private static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string(name.Select(c => invalid.Contains(c) || c == '/' || c == '\\' ? '_' : c).ToArray()).Trim();
        if (safe is "" or "." or ".." || safe.StartsWith("meta.json", StringComparison.OrdinalIgnoreCase))
            safe = "file_" + safe.Trim('.');
        return safe.Length > 120 ? safe[..80] + Path.GetExtension(safe) : safe;
    }

    private static string UniqueName(string name, HashSet<string> used)
    {
        var candidate = name;
        for (var i = 2; !used.Add(candidate); i++)
            candidate = $"{Path.GetFileNameWithoutExtension(name)}_{i}{Path.GetExtension(name)}";
        return candidate;
    }

    private sealed record FolderMeta(SourceInfo Source, List<FileMeta> Files);

    private sealed record FileMeta(string FileName, string ContentType, DocumentKind Kind);
}
