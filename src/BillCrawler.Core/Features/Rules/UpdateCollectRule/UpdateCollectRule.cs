using BillCrawler.Core.Shared.Classification;
using BillCrawler.Core.Shared.Storage;

namespace BillCrawler.Core.Features.Rules.UpdateCollectRule;

/// <summary>
/// Slice: change a collect rule. The id stays. Mails already collected stay stored; the change applies to the next
/// fetch (and a fetch for the rule collects what it matches now).
/// </summary>
public static class UpdateCollectRule
{
    public sealed record Command(string Id, string? Sender = null, string? SenderDomain = null, string? SubjectContains = null, DocumentType? DocumentType = null);

    public sealed class Handler(ICollectRuleStore rules) : IHandler
    {
        public async Task<CollectRule> HandleAsync(Command command, CancellationToken ct)
        {
            var existing = (await rules.ListAsync(ct)).FirstOrDefault(r => r.Id == command.Id)
                ?? throw new KeyNotFoundException($"Collect rule '{command.Id}' not found.");
            var rule = existing with
            {
                Sender = Clean(command.Sender),
                SenderDomain = Clean(command.SenderDomain)?.TrimStart('@', '.'),
                SubjectContains = Clean(command.SubjectContains),
                DocumentType = command.DocumentType,
            };
            if (rule.Sender is null && rule.SenderDomain is null)
                throw new ArgumentException("A collect rule needs a sender or a sender domain.");
            await rules.SaveAsync(rule, ct);
            return rule;
        }

        private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
