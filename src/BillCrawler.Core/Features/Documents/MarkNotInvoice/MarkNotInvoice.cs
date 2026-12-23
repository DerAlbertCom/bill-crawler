using BillCrawler.Core.Shared.Classification;
using BillCrawler.Core.Shared.Storage;
using Microsoft.Extensions.Logging;

namespace BillCrawler.Core.Features.Documents.MarkNotInvoice;

/// <summary>
/// Slice: the user says a source item (a mail with all its files) is not an invoice. Optionally a rule is saved, so
/// later items from the same sender, domain or with the same subject are recognized without asking again. The rule is
/// applied right away to stored items that have no invoice yet.
/// </summary>
public static class MarkNotInvoice
{
    /// <param name="DocumentId">Any file of the item; all files of that item are marked.</param>
    /// <param name="Rule">Conditions for future items; null marks only this item.</param>
    public sealed record Command(string DocumentId, RuleConditions? Rule = null);

    /// <summary>All set conditions must match. Each must match the marked item itself.</summary>
    public sealed record RuleConditions(string? Sender = null, string? SenderDomain = null, string? SubjectContains = null);

    /// <param name="Marked">Files of the item itself.</param>
    /// <param name="AlsoMatched">Files of other stored items the new rule marked.</param>
    public sealed record Result(int Marked, NotInvoiceRule? Rule, int AlsoMatched);

    /// <summary>Statuses a rule may overwrite on stored files: those were read and gave no invoice.</summary>
    private static readonly ProcessingStatus[] NoInvoiceYet =
        [ProcessingStatus.NeedsTemplate, ProcessingStatus.ParseFailed, ProcessingStatus.NeedsOcr];

    public sealed class Handler(IDocumentStore store, INotInvoiceRuleStore rules, ILogger<Handler> logger) : IHandler
    {
        public async Task<Result> HandleAsync(Command command, CancellationToken ct)
        {
            var doc = await store.GetAsync(command.DocumentId, ct) ?? throw new KeyNotFoundException($"Document '{command.DocumentId}' not found.");

            NotInvoiceRule? rule = null;
            if (command.Rule is { } c)
            {
                rule = new NotInvoiceRule(
                    NotInvoiceRule.IdFor(c.Sender, c.SenderDomain, c.SubjectContains),
                    Clean(c.Sender), Clean(c.SenderDomain)?.TrimStart('@', '.'), Clean(c.SubjectContains),
                    DateTimeOffset.UtcNow, doc.Id);
                if (!rule.HasConditions)
                    throw new ArgumentException("A rule needs a sender, a sender domain or a subject text.");
                if (!rule.Matches(doc.Source))
                    throw new ArgumentException("The rule does not match this mail itself; check sender, domain and subject text.");
                await rules.SaveAsync(rule, ct);
                logger.LogInformation("Saved not-an-invoice rule {Rule}", rule.Id);
            }

            var marked = 0;
            var alsoMatched = 0;
            var all = new List<CollectedDocument>();
            await foreach (var d in store.ListAsync(ct))
                all.Add(d);

            var mark = new ProcessingResult(ProcessingStatus.NotInvoice, null, null, ["Marked as not an invoice by the user."],
                DateTimeOffset.UtcNow, rule?.Id, UserMark.NotInvoice);
            foreach (var file in all.Where(d => d.Source == doc.Source))
            {
                await store.SaveResultAsync(file, mark, ct);
                marked++;
            }

            if (rule is not null)
            {
                foreach (var group in all.Where(d => d.Source != doc.Source && rule.Matches(d.Source)).GroupBy(d => d.Source))
                {
                    var files = new List<(CollectedDocument Doc, ProcessingResult? Result)>();
                    foreach (var file in group)
                        files.Add((file, await store.GetResultAsync(file, ct)));
                    foreach (var file in ToMarkByRule(files))
                    {
                        await store.SaveResultAsync(file, new ProcessingResult(ProcessingStatus.NotInvoice, null, null,
                            [$"Not an invoice by rule '{rule.Id}'."], DateTimeOffset.UtcNow, RuleId: rule.Id), ct);
                        alsoMatched++;
                    }
                }
            }

            return new Result(marked, rule, alsoMatched);
        }
    }

    /// <summary>
    /// The files of another item a new rule marks now: none if the item has an invoice or the user decided about it;
    /// otherwise those already read without finding one. Unread files are left to processing, which checks e-invoice data first.
    /// </summary>
    public static IEnumerable<CollectedDocument> ToMarkByRule(IReadOnlyList<(CollectedDocument Doc, ProcessingResult? Result)> files)
    {
        if (files.Any(f => f.Result?.Status is ProcessingStatus.Parsed or ProcessingStatus.Covered || f.Result?.Mark is not null))
            return [];
        return files.Where(f => f.Result is { } r && NoInvoiceYet.Contains(r.Status)).Select(f => f.Doc);
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
