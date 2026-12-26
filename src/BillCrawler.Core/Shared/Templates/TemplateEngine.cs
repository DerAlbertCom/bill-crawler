using System.Globalization;
using System.Text.RegularExpressions;
using BillCrawler.Core.Shared.Storage;

namespace BillCrawler.Core.Shared.Templates;

public sealed record FieldResult(string Field, string? Raw, object? Value, string? Error);

public sealed record TemplateParseResult(InvoiceData Invoice, IReadOnlyList<FieldResult> Fields)
{
    public IEnumerable<FieldResult> Errors => Fields.Where(f => f.Error is not null);

    /// <summary>Errors in the fields an invoice needs to count as parsed.</summary>
    public int RequiredMissing => Errors.Count(e => TemplateEngine.RequiredFields.Contains(e.Field));
}

/// <summary>The template chosen for a document, its result, and every template that matched (best first).</summary>
public sealed record TemplateAttempt(ParsingTemplate Template, TemplateParseResult Result, IReadOnlyList<ParsingTemplate> Candidates)
{
    public int RequiredMissing => Result.RequiredMissing;

    /// <summary>Lower is better: a missing required field weighs more than a missing invoice number.</summary>
    internal int Score => RequiredMissing * 2 + (string.IsNullOrWhiteSpace(Result.Invoice.InvoiceNumber) ? 1 : 0);
}

/// <summary>Applies <see cref="ParsingTemplate"/>s to text. Pure and deterministic: no I/O, no AI.</summary>
public static class TemplateEngine
{
    /// <summary>AI-written patterns are untrusted; a timeout stops catastrophic backtracking.</summary>
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant;

    /// <summary>
    /// The fields an invoice needs to count as parsed. The invoice number is not one of them: small receipts
    /// (Kleinbetragsrechnungen) and some payment receipts carry none. A template still reads it when there is one.
    /// </summary>
    public static readonly string[] RequiredFields = [nameof(InvoiceData.InvoiceDate), nameof(InvoiceData.GrossAmount)];

    public static bool Matches(ParsingTemplate template, string text, string? sender)
    {
        if (template.Match.RequiredText.Count == 0)
            return false; // a template without anchors would match everything

        if (template.Match.SenderDomains.Count > 0)
        {
            var domain = SenderDomain(sender);
            if (domain is null || !template.Match.SenderDomains.Any(d =>
                    domain.Equals(d, StringComparison.OrdinalIgnoreCase) ||
                    domain.EndsWith("." + d, StringComparison.OrdinalIgnoreCase)))
                return false;
        }

        return template.Match.RequiredText.All(t => text.Contains(t, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The best matching template: most anchors wins, so a specific layout beats a generic vendor template.</summary>
    public static ParsingTemplate? FindTemplate(IEnumerable<ParsingTemplate> templates, string text, string? sender) =>
        FindTemplates(templates, text, sender).FirstOrDefault();

    /// <summary>All matching templates, best first (most anchors, then highest version).</summary>
    public static IReadOnlyList<ParsingTemplate> FindTemplates(IEnumerable<ParsingTemplate> templates, string text, string? sender) =>
        templates
            .Where(t => Matches(t, text, sender))
            .OrderByDescending(t => t.Match.RequiredText.Count + t.Match.SenderDomains.Count)
            .ThenByDescending(t => t.Version)
            .ToList();

    /// <summary>
    /// Runs the matching templates best first and returns the first one that reads every required field and the
    /// invoice number. Anchors often identify only the vendor (a footer, a VAT id) and not its layout, so the
    /// best-ranked template is not always the one that fits. Otherwise the one with the fewest missing required
    /// fields wins, then the one with an invoice number, then the better rank. Null when no template matches.
    /// </summary>
    public static TemplateAttempt? ParseBest(IEnumerable<ParsingTemplate> templates, string text, string? sender)
    {
        var candidates = FindTemplates(templates, text, sender);
        TemplateAttempt? best = null;
        foreach (var template in candidates)
        {
            var attempt = new TemplateAttempt(template, Parse(template, text), candidates);
            if (attempt.Score == 0)
                return attempt;
            if (best is null || attempt.Score < best.Score)
                best = attempt;
        }
        return best;
    }

    public static TemplateParseResult Parse(ParsingTemplate template, string text)
    {
        var results = template.Fields.All.Select(f => ParseField(f.Name, f.Rule, text)).ToList();
        // A vendor rule that misses falls back to the template's vendor name; that is no error.
        var vendorIndex = results.FindIndex(r => r.Field == nameof(TemplateFields.VendorName));
        if (results[vendorIndex].Error is not null)
            results[vendorIndex] = results[vendorIndex] with { Error = null };
        object? V(string name) => results.First(r => r.Field == name).Value;

        var invoice = new InvoiceData
        {
            VendorName = V(nameof(InvoiceData.VendorName)) as string is { Length: > 0 } vendor ? vendor : template.VendorName,
            InvoiceNumber = V(nameof(InvoiceData.InvoiceNumber)) as string,
            InvoiceDate = V(nameof(InvoiceData.InvoiceDate)) as DateOnly?,
            DueDate = V(nameof(InvoiceData.DueDate)) as DateOnly?,
            NetAmount = V(nameof(InvoiceData.NetAmount)) as decimal?,
            TaxAmount = V(nameof(InvoiceData.TaxAmount)) as decimal?,
            GrossAmount = V(nameof(InvoiceData.GrossAmount)) as decimal?,
            Currency = (V(nameof(InvoiceData.Currency)) as string)?.ToUpperInvariant(),
            CustomerNumber = V(nameof(InvoiceData.CustomerNumber)) as string,
            DocumentType = template.DocumentType,
        };

        // Required fields without a rule are errors too.
        foreach (var required in RequiredFields)
        {
            var i = results.FindIndex(r => r.Field == required);
            if (results[i] is { Value: null, Error: null })
                results[i] = results[i] with { Error = "required field has no rule or no value" };
        }

        return new TemplateParseResult(invoice, results);
    }

    public static FieldResult ParseField(string name, FieldRule? rule, string text)
    {
        if (rule is null)
            return new FieldResult(name, null, null, null);

        string? raw;
        if (!string.IsNullOrEmpty(rule.Constant))
        {
            raw = rule.Constant;
        }
        else if (!string.IsNullOrEmpty(rule.Pattern))
        {
            try
            {
                var regex = new Regex(rule.Pattern, Options, RegexTimeout);
                if (!regex.GetGroupNames().Contains("value"))
                    return new FieldResult(name, null, null, "pattern has no named group 'value'");
                var matches = regex.Matches(text).Where(m => m.Groups["value"].Success).ToList();
                if (matches.Count == 0)
                    return new FieldResult(name, null, null, "pattern did not match");
                raw = (rule.Pick == FieldPick.Last ? matches[^1] : matches[0]).Groups["value"].Value.Trim();
            }
            catch (RegexParseException ex)
            {
                return new FieldResult(name, null, null, $"invalid pattern: {ex.Message}");
            }
            catch (RegexMatchTimeoutException)
            {
                return new FieldResult(name, null, null, "pattern timed out");
            }
        }
        else
        {
            return new FieldResult(name, null, null, "rule has neither pattern nor constant");
        }

        return Convert(name, rule, raw);
    }

    private static FieldResult Convert(string name, FieldRule rule, string raw)
    {
        var culture = CultureFor(rule.Culture);
        switch (rule.Type)
        {
            case FieldType.Date:
                var formats = string.IsNullOrEmpty(rule.DateFormat) ? ["dd.MM.yyyy", "d.M.yyyy", "yyyy-MM-dd", "dd.MM.yy"] : new[] { rule.DateFormat };
                return DateOnly.TryParseExact(raw, formats, culture, DateTimeStyles.AllowWhiteSpaces, out var date)
                    ? new FieldResult(name, raw, date, null)
                    : new FieldResult(name, raw, null, $"'{raw}' is not a date in format {string.Join(" or ", formats)}");

            case FieldType.Decimal:
                return TryParseAmount(raw, culture, out var amount)
                    ? new FieldResult(name, raw, amount, null)
                    : new FieldResult(name, raw, null, $"'{raw}' is not an amount ({culture.Name})");

            default:
                return new FieldResult(name, raw, raw, null);
        }
    }

    /// <summary>Parses amounts like <c>1.234,56 €</c>, <c>-12,00</c> or <c>EUR 1,234.56</c> in the given culture.
    /// An amount in parentheses, as on credit notes (<c>EUR (32.45)</c>), is negative.</summary>
    public static bool TryParseAmount(string raw, CultureInfo culture, out decimal amount)
    {
        var cleaned = new string(raw.Where(c => char.IsDigit(c) || c is '.' or ',' or '-' or '+').ToArray());
        var negative = cleaned.StartsWith('-') || raw.TrimEnd().EndsWith('-') || InParentheses(raw);
        cleaned = cleaned.Trim('-', '+');
        var ok = decimal.TryParse(cleaned, NumberStyles.AllowThousands | NumberStyles.AllowDecimalPoint, culture, out amount);
        if (ok && negative)
            amount = -amount;
        return ok;
    }

    /// <summary>True when the parentheses hold the digits and nothing but an amount, so not for "(incl. 19 % VAT) 4.77".</summary>
    private static bool InParentheses(string raw)
    {
        int open = raw.IndexOf('('), close = raw.LastIndexOf(')');
        return open >= 0 && close > open
            && raw[(open + 1)..close].Any(char.IsDigit) && !raw[(open + 1)..close].Any(c => c is '(' or ')' or '%')
            && raw[(open + 1)..close].Count(char.IsLetter) <= 3 // a currency code
            && !raw[..open].Any(char.IsDigit) && !raw[(close + 1)..].Any(char.IsDigit);
    }

    private static CultureInfo CultureFor(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return CultureInfo.GetCultureInfo("de-DE");
        try
        {
            return CultureInfo.GetCultureInfo(name);
        }
        catch (CultureNotFoundException)
        {
            return CultureInfo.GetCultureInfo("de-DE");
        }
    }

    private static string? SenderDomain(string? sender)
    {
        if (string.IsNullOrWhiteSpace(sender))
            return null;
        var at = sender.LastIndexOf('@');
        return (at >= 0 ? sender[(at + 1)..] : sender).Trim().TrimEnd('>').ToLowerInvariant();
    }
}
