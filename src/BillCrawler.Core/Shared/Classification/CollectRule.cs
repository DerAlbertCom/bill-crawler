using System.Text.Json.Serialization;
using BillCrawler.Core.Shared.Storage;

namespace BillCrawler.Core.Shared.Classification;

/// <summary>
/// Collects mails that the invoice keywords miss, e.g. a monthly usage overview ("Q-Park Übersicht der Parkvorgänge"
/// with "Monatliche Übersicht.pdf"). The opposite of <see cref="NotInvoiceRule"/>, with the same conditions: every
/// condition that is set must match (<see cref="MailConditions"/>); a rule without conditions is invalid.
/// </summary>
/// <param name="DocumentType">What the collected documents are, when the user knows it (e.g. <see cref="Storage.DocumentType.Statement"/>).
/// Passed to the AI when a template is learned for them.</param>
public sealed record CollectRule(
    string Id,
    string? Sender,
    string? SenderDomain,
    string? SubjectContains,
    DocumentType? DocumentType,
    DateTimeOffset CreatedAt)
{
    [JsonIgnore]
    public bool HasConditions => MailConditions.Any(Sender, SenderDomain, SubjectContains);

    public bool Matches(SourceInfo source) => MailConditions.Matches(Sender, SenderDomain, SubjectContains, source);

    /// <summary>The first rule that matches the source item, if any.</summary>
    public static CollectRule? FindMatch(IEnumerable<CollectRule> rules, SourceInfo source) =>
        rules.FirstOrDefault(r => r.Matches(source));
}

/// <summary>Stores the collect rules.</summary>
public interface ICollectRuleStore
{
    Task<IReadOnlyList<CollectRule>> ListAsync(CancellationToken ct = default);

    /// <summary>Adds the rule, or replaces the one with the same id.</summary>
    Task SaveAsync(CollectRule rule, CancellationToken ct = default);

    /// <summary>False when no rule has this id.</summary>
    Task<bool> DeleteAsync(string id, CancellationToken ct = default);
}
