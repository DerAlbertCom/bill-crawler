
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
/// <param name="Origin">Where the file came from when it is added to another source's item, e.g.
/// <c>portal:congstar:7699540283</c> for a portal PDF filed under its notification mail. Null for the item's own files.</param>
public sealed record IncomingFile(string FileName, string ContentType, byte[] Content, string? Origin = null);

public interface IDocumentStore
{
    /// <summary>True when the source item (e.g. one mail) has already been stored.</summary>
    bool Exists(SourceInfo source);

    /// <summary>Saves all files of one source item into its own folder.</summary>
    Task<IReadOnlyList<CollectedDocument>> SaveAsync(SourceInfo source, IReadOnlyList<IncomingFile> files, CancellationToken ct = default);

    /// <summary>
    /// Adds files to an item that <see cref="Exists"/>, e.g. an invoice PDF downloaded from a portal to the mail that
    /// announced it, so both show as one entry. Names already in the item get a suffix.
    /// </summary>
    Task<IReadOnlyList<CollectedDocument>> AddFilesAsync(SourceInfo source, IReadOnlyList<IncomingFile> files, CancellationToken ct = default) =>
        throw new NotSupportedException($"{GetType().Name} cannot add files to a stored item.");

    IAsyncEnumerable<CollectedDocument> ListAsync(CancellationToken ct = default);

    /// <summary>Replaces the stored source details of an item that <see cref="Exists"/> (e.g. the folder a mail moved to).</summary>
    Task UpdateSourceAsync(SourceInfo source, CancellationToken ct = default);

    /// <summary>The stored source details of an item, or null when it is not stored.</summary>
    Task<SourceInfo?> GetSourceAsync(SourceInfo source, CancellationToken ct = default);

    /// <summary>
    /// Documents whose source item was received in [<paramref name="receivedFrom"/>, <paramref name="receivedBefore"/>);
    /// null means open-ended. A store can skip whole folders outside the range instead of reading everything.
    /// </summary>
    IAsyncEnumerable<CollectedDocument> ListAsync(DateTimeOffset? receivedFrom, DateTimeOffset? receivedBefore, CancellationToken ct = default) =>
        ListAsync(ct).Where(d => IsReceivedIn(d.Source, receivedFrom, receivedBefore));

    public static bool IsReceivedIn(SourceInfo source, DateTimeOffset? from, DateTimeOffset? before) =>
        (from is null || source.ReceivedAt >= from) && (before is null || source.ReceivedAt < before);

    Task<CollectedDocument?> GetAsync(string id, CancellationToken ct = default);

    Task SaveResultAsync(CollectedDocument document, ProcessingResult result, CancellationToken ct = default);

    Task<ProcessingResult?> GetResultAsync(CollectedDocument document, CancellationToken ct = default);
}
