using BillCrawler.Core.Shared.Classification;

namespace BillCrawler.Core.Features.Rules.ListRules;

/// <summary>Slice: list the not-an-invoice rules.</summary>
public static class ListRules
{
    public sealed class Handler(INotInvoiceRuleStore rules) : IHandler
    {
        public Task<IReadOnlyList<NotInvoiceRule>> HandleAsync(CancellationToken ct) => rules.ListAsync(ct);
    }
}
