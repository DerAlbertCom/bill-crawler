using BillCrawler.Core.Shared.Templates;

namespace BillCrawler.Core.Features.Templates.ListTemplates;

/// <summary>Slice: list the stored parsing templates.</summary>
public static class ListTemplates
{
    public sealed class Handler(ITemplateStore templates) : IHandler
    {
        public Task<IReadOnlyList<ParsingTemplate>> HandleAsync(CancellationToken ct) => templates.ListAsync(ct);
    }
}
