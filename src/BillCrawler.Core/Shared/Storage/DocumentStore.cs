
namespace BillCrawler.Core.Shared.Storage;

public sealed class StorageOptions
{
    public const string SectionName = "Storage";

    /// <summary>
    /// Root folder for documents, templates and auth state, shared by CLI and API.
    /// Empty means <see cref="DefaultDataDirectory"/>. Supports <c>~</c> and environment variables;
    /// relative paths resolve against the working directory.
    /// </summary>
    public string? DataDirectory { get; set; }

    /// <summary>The per-user app data folder: <c>~/.local/share/bill-crawler</c> on Linux, <c>%LOCALAPPDATA%\bill-crawler</c> on Windows.</summary>
    public static string DefaultDataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "bill-crawler");

    public string ResolvedDataDirectory
    {
        get
        {
            if (string.IsNullOrWhiteSpace(DataDirectory))
                return DefaultDataDirectory;
            var path = Environment.ExpandEnvironmentVariables(DataDirectory.Trim());
            if (path == "~" || path.StartsWith("~/") || path.StartsWith("~\\"))
                path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path.TrimStart('~').TrimStart('/', '\\'));
            return Path.GetFullPath(path);
        }
    }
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
