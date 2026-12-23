using BillCrawler.Core.Shared.Classification;
using BillCrawler.Core.Shared.Storage;
using Microsoft.Extensions.Logging;

namespace BillCrawler.Core.Features.Rules.UpdateRule;

/// <summary>
/// Slice: change the conditions of a not-an-invoice rule. The id stays, so files keep pointing at it. Files only the
/// rule had marked go back to <see cref="ProcessingStatus.New"/> (the next processing run checks them against the rules
/// again), and stored items the changed rule matches now are marked, as when a rule is created. Items the user marked by
/// hand stay as they are.
/// </summary>
public static class UpdateRule
{
    public sealed record Command(string Id, string? Sender = null, string? SenderDomain = null, string? SubjectContains = null);

    /// <param name="Reset">Files set back to New.</param>
    /// <param name="Marked">Stored files the changed rule marked.</param>
    public sealed record Result(NotInvoiceRule Rule, int Reset, int Marked);

    public sealed class Handler(INotInvoiceRuleStore rules, IDocumentStore store, ILogger<Handler> logger) : IHandler
    {
        public async Task<Result> HandleAsync(Command command, CancellationToken ct)
        {
            var existing = (await rules.ListAsync(ct)).FirstOrDefault(r => r.Id == command.Id)
                ?? throw new KeyNotFoundException($"Rule '{command.Id}' not found.");
            var rule = existing with
            {
                Sender = Clean(command.Sender),
                SenderDomain = Clean(command.SenderDomain)?.TrimStart('@', '.'),
                SubjectContains = Clean(command.SubjectContains),
            };
            if (!rule.HasConditions)
                throw new ArgumentException("A rule needs a sender, a sender domain or a subject text.");
            await rules.SaveAsync(rule, ct);

            var all = new List<CollectedDocument>();
            await foreach (var doc in store.ListAsync(ct))
                all.Add(doc);
            var reset = 0;
            foreach (var doc in all)
            {
                if (await store.GetResultAsync(doc, ct) is not { Status: ProcessingStatus.NotInvoice, Mark: null } result || result.RuleId != rule.Id)
                    continue;
                await store.SaveResultAsync(doc, new ProcessingResult(ProcessingStatus.New, null, null, [], DateTimeOffset.UtcNow), ct);
                reset++;
            }
            var marked = await NotInvoiceMarking.ApplyAsync(rule, store, all, null, ct);
            logger.LogInformation("Changed rule {Rule}: {Reset} file(s) reset to New, {Marked} marked", rule.Id, reset, marked);
            return new Result(rule, reset, marked);
        }

        private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
