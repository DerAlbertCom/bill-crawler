using System.Text;
using BillCrawler.Core.Shared.Storage;

namespace BillCrawler.Core.Shared.Classification;

/// <summary>
/// The conditions mail rules share (<see cref="NotInvoiceRule"/>, <see cref="CollectRule"/>): every condition that is
/// set must match, and a rule without any condition matches nothing.
/// </summary>
public static class MailConditions
{
    public static bool Any(string? sender, string? senderDomain, string? subjectContains) =>
        !string.IsNullOrWhiteSpace(sender) || !string.IsNullOrWhiteSpace(senderDomain) || !string.IsNullOrWhiteSpace(subjectContains);

    /// <param name="sender">Exact sender address, case ignored.</param>
    /// <param name="senderDomain">Sender domain; subdomains match too (<c>spiegel.de</c> matches <c>angebote.spiegel.de</c>).</param>
    /// <param name="subjectContains">Text the subject must contain, case ignored.</param>
    public static bool Matches(string? sender, string? senderDomain, string? subjectContains, SourceInfo source)
    {
        if (!Any(sender, senderDomain, subjectContains))
            return false;
        if (!string.IsNullOrWhiteSpace(sender) && !string.Equals(source.Sender?.Trim(), sender.Trim(), StringComparison.OrdinalIgnoreCase))
            return false;
        if (!string.IsNullOrWhiteSpace(senderDomain))
        {
            var domain = DomainOf(source.Sender);
            var wanted = senderDomain.Trim().TrimStart('@', '.');
            if (domain is null || !(domain.Equals(wanted, StringComparison.OrdinalIgnoreCase) ||
                                    domain.EndsWith("." + wanted, StringComparison.OrdinalIgnoreCase)))
                return false;
        }
        if (!string.IsNullOrWhiteSpace(subjectContains) &&
            source.Subject?.Contains(subjectContains.Trim(), StringComparison.OrdinalIgnoreCase) != true)
            return false;
        return true;
    }

    /// <summary>A readable id from the conditions, so the same conditions always give the same rule.</summary>
    public static string IdFor(string? sender, string? senderDomain, string? subjectContains)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(sender)) parts.Add("from-" + sender);
        if (!string.IsNullOrWhiteSpace(senderDomain)) parts.Add("domain-" + senderDomain.TrimStart('@', '.'));
        if (!string.IsNullOrWhiteSpace(subjectContains)) parts.Add("subject-" + subjectContains);
        var slug = new StringBuilder();
        foreach (var c in string.Join('-', parts).ToLowerInvariant())
            slug.Append(char.IsAsciiLetterOrDigit(c) ? c : '-');
        var id = string.Join('-', slug.ToString().Split('-', StringSplitOptions.RemoveEmptyEntries));
        return id.Length > 80 ? id[..80].TrimEnd('-') : id;
    }

    public static string? DomainOf(string? sender)
    {
        if (string.IsNullOrWhiteSpace(sender))
            return null;
        var at = sender.LastIndexOf('@');
        return (at >= 0 ? sender[(at + 1)..] : sender).Trim().TrimEnd('>').ToLowerInvariant();
    }
}
