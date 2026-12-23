
namespace BillCrawler.Core.Shared.Storage;

public sealed class StorageOptions
{
    public const string SectionName = "Storage";

    /// <summary>Root folder for documents, templates and auth state. Relative paths resolve against the working directory.</summary>
    public string DataDirectory { get; set; } = "data";

    public string ResolvedDataDirectory => Path.GetFullPath(DataDirectory);
}

/// <summary>A file a source hands to the store.</summary>
public sealed record IncomingFile(string FileName, string ContentType, byte[] Content);

public interface IDocumentStore
{
    /// <summary>True when the source item (e.g. one mail) has already been stored.</summary>
    bool Exists(SourceInfo source);

    /// <summary>Saves all files of one source item into its own folder.</summary>
    Task<IReadOnlyList<CollectedDocument>> SaveAsync(SourceInfo source, IReadOnlyList<IncomingFile> files, CancellationToken ct = default);

    IAsyncEnumerable<CollectedDocument> ListAsync(CancellationToken ct = default);

    Task<CollectedDocument?> GetAsync(string id, CancellationToken ct = default);

    Task SaveResultAsync(CollectedDocument document, ProcessingResult result, CancellationToken ct = default);

    Task<ProcessingResult?> GetResultAsync(CollectedDocument document, CancellationToken ct = default);
}
