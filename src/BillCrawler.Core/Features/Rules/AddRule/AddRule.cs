using BillCrawler.Core.Shared.Classification;
using BillCrawler.Core.Shared.Storage;
using Microsoft.Extensions.Logging;

namespace BillCrawler.Core.Features.Rules.AddRule;

/// <summary>
/// Slice: add a not-an-invoice rule by hand (usually one comes from marking a mail, <c>MarkNotInvoice</c>). It is applied
/// right away to stored items that have no invoice yet.
/// </summary>
public static class AddRule
{
    public sealed record Command(string? Sender = null, string? SenderDomain = null, string? SubjectContains = null);

    /// <param name="Marked">Stored files the new rule marked.</param>
    public sealed record Result(NotInvoiceRule Rule, int Marked);

    public sealed class Handler(INotInvoiceRuleStore rules, IDocumentStore store, ILogger<Handler> logger) : IHandler
    {
        public async Task<Result> HandleAsync(Command command, CancellationToken ct)
        {
            var sender = Clean(command.Sender);
            var domain = Clean(command.SenderDomain)?.TrimStart('@', '.');
            var subject = Clean(command.SubjectContains);
            var rule = new NotInvoiceRule(MailConditions.IdFor(sender, domain, subject), sender, domain, subject, DateTimeOffset.UtcNow, null);
            if (!rule.HasConditions)
                throw new ArgumentException("A rule needs a sender, a sender domain or a subject text.");
            await rules.SaveAsync(rule, ct);

            var all = new List<CollectedDocument>();
            await foreach (var doc in store.ListAsync(ct))
                all.Add(doc);
            var marked = await NotInvoiceMarking.ApplyAsync(rule, store, all, null, ct);
            logger.LogInformation("Saved not-an-invoice rule {Rule}; {Marked} stored file(s) marked", rule.Id, marked);
            return new Result(rule, marked);
        }

        private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
