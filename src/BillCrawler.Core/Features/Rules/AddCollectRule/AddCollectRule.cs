using BillCrawler.Core.Shared.Classification;
using BillCrawler.Core.Shared.Storage;
using Microsoft.Extensions.Logging;

namespace BillCrawler.Core.Features.Rules.AddCollectRule;

/// <summary>
/// Slice: collect mails the invoice keywords miss (a sender's monthly overview, a usage statement). Such a mail was
/// never stored, so the rule is written from its sender and subject. Mails from before the rule are picked up by a
/// mail fetch with a start date: it looks again at every mail that is not stored yet.
/// </summary>
public static class AddCollectRule
{
    /// <param name="DocumentType">What the mails bring, e.g. <see cref="Shared.Storage.DocumentType.Statement"/>; null when unknown.</param>
    public sealed record Command(string? Sender = null, string? SenderDomain = null, string? SubjectContains = null, DocumentType? DocumentType = null);

    public sealed class Handler(ICollectRuleStore rules, ILogger<Handler> logger) : IHandler
    {
        public async Task<CollectRule> HandleAsync(Command command, CancellationToken ct)
        {
            var sender = Clean(command.Sender);
            var domain = Clean(command.SenderDomain)?.TrimStart('@', '.');
            var subject = Clean(command.SubjectContains);
            if (sender is null && domain is null)
                // A subject text alone would act like a global keyword, for every sender.
                throw new ArgumentException("A collect rule needs a sender or a sender domain.");

            var rule = new CollectRule(MailConditions.IdFor(sender, domain, subject), sender, domain, subject, command.DocumentType, DateTimeOffset.UtcNow);
            await rules.SaveAsync(rule, ct);
            logger.LogInformation("Saved collect rule {Rule}", rule.Id);
            return rule;
        }

        private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
