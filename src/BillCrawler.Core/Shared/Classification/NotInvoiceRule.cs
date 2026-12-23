using System.Text.Json.Serialization;
using BillCrawler.Core.Shared.Storage;

namespace BillCrawler.Core.Shared.Classification;

/// <summary>
/// Marks collected items as not being invoices (newsletters, shipping notices, reminders, …), so they need no template.
/// Every condition that is set must match; a rule without conditions is invalid.
/// </summary>
/// <param name="Sender">Exact sender address, case ignored.</param>
/// <param name="SenderDomain">Sender domain; subdomains match too (<c>spiegel.de</c> matches <c>angebote.spiegel.de</c>).</param>
/// <param name="SubjectContains">Text the subject must contain, case ignored.</param>
/// <param name="LearnedFrom">The document the rule was created from.</param>
public sealed record NotInvoiceRule(
    string Id,
    string? Sender,
    string? SenderDomain,
    string? SubjectContains,
    DateTimeOffset CreatedAt,
    string? LearnedFrom)
{
    [JsonIgnore]
    public bool HasConditions => MailConditions.Any(Sender, SenderDomain, SubjectContains);

    public bool Matches(SourceInfo source) => MailConditions.Matches(Sender, SenderDomain, SubjectContains, source);

    /// <summary>A readable id from the conditions, so the same conditions always give the same rule.</summary>
    public static string IdFor(string? sender, string? senderDomain, string? subjectContains) =>
        MailConditions.IdFor(sender, senderDomain, subjectContains);

    public static string? DomainOf(string? sender) => MailConditions.DomainOf(sender);

    /// <summary>The first rule that matches the source item, if any.</summary>
    public static NotInvoiceRule? FindMatch(IEnumerable<NotInvoiceRule> rules, SourceInfo source) =>
        rules.FirstOrDefault(r => r.Matches(source));
}

/// <summary>Stores the not-an-invoice rules.</summary>
public interface INotInvoiceRuleStore
{
    Task<IReadOnlyList<NotInvoiceRule>> ListAsync(CancellationToken ct = default);

    /// <summary>Adds the rule, or replaces the one with the same id.</summary>
    Task SaveAsync(NotInvoiceRule rule, CancellationToken ct = default);

    /// <summary>False when no rule has this id.</summary>
    Task<bool> DeleteAsync(string id, CancellationToken ct = default);
}
