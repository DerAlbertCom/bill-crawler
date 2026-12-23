using System.Text.RegularExpressions;

namespace BillCrawler.Core.Shared.Templates;

/// <summary>Port: where parsing templates are kept.</summary>
public interface ITemplateStore
{
    Task<IReadOnlyList<ParsingTemplate>> ListAsync(CancellationToken ct = default);

    Task<ParsingTemplate?> GetAsync(string id, CancellationToken ct = default);

    /// <summary>Saves the template under <see cref="TemplateIds.Slug"/> of its id; an existing id gets its version raised.</summary>
    Task<ParsingTemplate> SaveAsync(ParsingTemplate template, CancellationToken ct = default);
}

public static partial class TemplateIds
{
    public static string Slug(string value)
    {
        var slug = NonSlug().Replace(value.ToLowerInvariant()
            .Replace("ä", "ae").Replace("ö", "oe").Replace("ü", "ue").Replace("ß", "ss"), "-").Trim('-');
        return slug.Length == 0 ? "template" : slug.Length > 60 ? slug[..60] : slug;
    }

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NonSlug();
}
