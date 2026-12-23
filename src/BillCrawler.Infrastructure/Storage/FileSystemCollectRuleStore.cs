using System.Text.Json;
using BillCrawler.Core.Shared.Classification;
using BillCrawler.Core.Shared.Storage;
using Microsoft.Extensions.Options;

namespace BillCrawler.Infrastructure.Storage;

/// <summary>All collect rules in one file, <c>{data}/rules/collect.json</c>, readable and editable by hand.</summary>
public sealed class FileSystemCollectRuleStore(IOptions<StorageOptions> options) : ICollectRuleStore
{
    private readonly SemaphoreSlim _lock = new(1, 1);

    private string FilePath => Path.Combine(options.Value.ResolvedDataDirectory, "rules", "collect.json");

    public async Task<IReadOnlyList<CollectRule>> ListAsync(CancellationToken ct = default)
    {
        if (!File.Exists(FilePath))
            return [];
        await using var stream = File.OpenRead(FilePath);
        return await JsonSerializer.DeserializeAsync<List<CollectRule>>(stream, FileSystemDocumentStore.Json, ct) ?? [];
    }

    public async Task SaveAsync(CollectRule rule, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var rules = (await ListAsync(ct)).Where(r => r.Id != rule.Id).Append(rule).OrderBy(r => r.Id).ToList();
            await WriteAsync(rules, ct);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<bool> DeleteAsync(string id, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var rules = (await ListAsync(ct)).ToList();
            if (rules.RemoveAll(r => r.Id == id) == 0)
                return false;
            await WriteAsync(rules, ct);
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task WriteAsync(List<CollectRule> rules, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var temp = FilePath + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(rules, FileSystemDocumentStore.Json), ct);
        File.Move(temp, FilePath, overwrite: true);
    }
}
