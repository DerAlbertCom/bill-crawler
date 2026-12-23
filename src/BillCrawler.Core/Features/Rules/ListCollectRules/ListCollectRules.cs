using BillCrawler.Core.Shared.Classification;

namespace BillCrawler.Core.Features.Rules.ListCollectRules;

/// <summary>Slice: list the collect rules.</summary>
public static class ListCollectRules
{
    public sealed class Handler(ICollectRuleStore rules) : IHandler
    {
        public Task<IReadOnlyList<CollectRule>> HandleAsync(CancellationToken ct) => rules.ListAsync(ct);
    }
}
