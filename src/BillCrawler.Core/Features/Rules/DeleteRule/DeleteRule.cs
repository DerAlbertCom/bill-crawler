using BillCrawler.Core.Shared.Classification;
using BillCrawler.Core.Shared.Storage;

namespace BillCrawler.Core.Features.Rules.DeleteRule;

/// <summary>
/// Slice: delete a not-an-invoice rule. Files only the rule had marked go back to <see cref="ProcessingStatus.New"/>,
/// so the next processing run reads them again; items the user marked by hand stay marked.
/// </summary>
public static class DeleteRule
{
    public sealed record Command(string Id);

    /// <param name="Reset">Files set back to New.</param>
    public sealed record Result(int Reset);

    public sealed class Handler(INotInvoiceRuleStore rules, IDocumentStore store) : IHandler
    {
        public async Task<Result> HandleAsync(Command command, CancellationToken ct)
        {
            if (!await rules.DeleteAsync(command.Id, ct))
                throw new KeyNotFoundException($"Rule '{command.Id}' not found.");

            var reset = 0;
            await foreach (var doc in store.ListAsync(ct))
            {
                if (await store.GetResultAsync(doc, ct) is not { Status: ProcessingStatus.NotInvoice, Mark: null } result || result.RuleId != command.Id)
                    continue;
                await store.SaveResultAsync(doc, new ProcessingResult(ProcessingStatus.New, null, null, [], DateTimeOffset.UtcNow), ct);
                reset++;
            }
            return new Result(reset);
        }
    }
}
