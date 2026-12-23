using BillCrawler.Core.Shared.Storage;

namespace BillCrawler.Core.Shared.Classification;

/// <summary>Applies a not-an-invoice rule to items already stored (when the rule is created or changed).</summary>
public static class NotInvoiceMarking
{
    /// <summary>Statuses a rule may overwrite on stored files: those were read and gave no invoice.</summary>
    private static readonly ProcessingStatus[] NoInvoiceYet =
        [ProcessingStatus.NeedsTemplate, ProcessingStatus.ParseFailed, ProcessingStatus.NeedsOcr];

    /// <summary>Marks the matching stored items the rule may mark (<see cref="ToMarkByRule"/>). Returns the files marked.</summary>
    /// <param name="except">An item to leave alone, e.g. the one the user has just marked by hand.</param>
    public static async Task<int> ApplyAsync(NotInvoiceRule rule, IDocumentStore store, IEnumerable<CollectedDocument> all, SourceInfo? except, CancellationToken ct)
    {
        var marked = 0;
        foreach (var group in all.Where(d => d.Source != except && rule.Matches(d.Source)).GroupBy(d => d.Source))
        {
            var files = new List<(CollectedDocument Doc, ProcessingResult? Result)>();
            foreach (var file in group)
                files.Add((file, await store.GetResultAsync(file, ct)));
            foreach (var file in ToMarkByRule(files))
            {
                await store.SaveResultAsync(file, new ProcessingResult(ProcessingStatus.NotInvoice, null, null,
                    [$"Not an invoice by rule '{rule.Id}'."], DateTimeOffset.UtcNow, RuleId: rule.Id), ct);
                marked++;
            }
        }
        return marked;
    }

    /// <summary>
    /// The files of an item a rule marks now: none if the item has an invoice or the user decided about it;
    /// otherwise those already read without finding one. Unread files are left to processing, which checks e-invoice data first.
    /// </summary>
    public static IEnumerable<CollectedDocument> ToMarkByRule(IReadOnlyList<(CollectedDocument Doc, ProcessingResult? Result)> files)
    {
        if (files.Any(f => f.Result?.Status is ProcessingStatus.Parsed or ProcessingStatus.Covered || f.Result?.Mark is not null))
            return [];
        return files.Where(f => f.Result is { } r && NoInvoiceYet.Contains(r.Status)).Select(f => f.Doc);
    }
}
