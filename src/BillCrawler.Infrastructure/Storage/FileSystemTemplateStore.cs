using System.Text.Json;
using BillCrawler.Core.Shared.Templates;
using BillCrawler.Core.Shared.Storage;
using Microsoft.Extensions.Options;

namespace BillCrawler.Infrastructure.Storage;

/// <summary>One JSON file per template in <c>{data}/templates</c>, readable and editable by hand and easy to version in git.</summary>
public sealed class FileSystemTemplateStore(IOptions<StorageOptions> options) : ITemplateStore
{
    private string Root => Path.Combine(options.Value.ResolvedDataDirectory, "templates");

    public async Task<IReadOnlyList<ParsingTemplate>> ListAsync(CancellationToken ct = default)
    {
        if (!Directory.Exists(Root))
            return [];
        var templates = new List<ParsingTemplate>();
        foreach (var file in Directory.EnumerateFiles(Root, "*.json").Order())
        {
            await using var stream = File.OpenRead(file);
            var template = await JsonSerializer.DeserializeAsync<ParsingTemplate>(stream, FileSystemDocumentStore.Json, ct);
            if (template is not null)
                templates.Add(template);
        }
        return templates;
    }

    public async Task<ParsingTemplate?> GetAsync(string id, CancellationToken ct = default)
    {
        var path = PathFor(id);
        if (!File.Exists(path))
            return null;
        await using var stream = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<ParsingTemplate>(stream, FileSystemDocumentStore.Json, ct);
    }

    public async Task<ParsingTemplate> SaveAsync(ParsingTemplate template, CancellationToken ct = default)
    {
        template.Id = TemplateIds.Slug(string.IsNullOrWhiteSpace(template.Id) ? template.VendorName : template.Id);
        var existing = await GetAsync(template.Id, ct);
        if (existing is not null)
            template.Version = existing.Version + 1;

        Directory.CreateDirectory(Root);
        await File.WriteAllTextAsync(PathFor(template.Id), JsonSerializer.Serialize(template, FileSystemDocumentStore.Json), ct);
        return template;
    }

    private string PathFor(string id) => Path.Combine(Root, TemplateIds.Slug(id) + ".json");
}
