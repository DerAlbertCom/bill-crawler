using System.Globalization;
using System.Text.Json;
using BillCrawler.Core.Shared.Ai;
using BillCrawler.Core.Shared.Classification;
using BillCrawler.Core.Shared.EInvoices;
using BillCrawler.Core.Shared.Storage;
using BillCrawler.Core.Shared.Templates;
using BillCrawler.Core.Shared.Text;
using Microsoft.Extensions.Logging;

namespace BillCrawler.Core.Features.Templates.LearnTemplate;

/// <summary>
/// Slice: let an AI write a deterministic template for a document nobody can parse yet.
/// The AI extracts the values and writes the template; the template engine then applies the template to the
/// same text, and only a template that reproduces the AI's values is saved. Mismatches go back to the AI.
/// </summary>
public static class LearnTemplate
{
    public sealed record Command(string DocumentId, string? Hint = null, int MaxAttempts = 3, bool Save = true);

    public sealed record Result(
        bool Success,
        ParsingTemplate? Template,
        InvoiceData? Invoice,
        int Attempts,
        IReadOnlyList<string> Problems,
        string Model);

    /// <summary>Above this the text is not a single invoice; better to fail than to send half a document.</summary>
    private const int MaxTextLength = 200_000;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public sealed class Handler(
        IDocumentStore store,
        ITemplateStore templates,
        ICollectRuleStore collectRules,
        ITextExtractor extractor,
        IAiClient ai,
        ILogger<Handler> logger) : IHandler
    {
        public async Task<Result> HandleAsync(Command command, CancellationToken ct)
        {
            var doc = await store.GetAsync(command.DocumentId, ct) ?? throw new KeyNotFoundException($"Document '{command.DocumentId}' not found.");
            var text = await extractor.ExtractAsync(doc, ct);
            // Only XML the reader understands makes a template unnecessary; other embedded XML is no reason to refuse.
            if (text.EmbeddedInvoiceXml is { } xml && EInvoiceXmlReader.TryRead(xml, out _))
                return Fail("The document carries a structured e-invoice (ZUGFeRD / XRechnung); it is read directly and needs no template.");
            if (text.NeedsOcr)
                return Fail("The document has no text layer; OCR is required before a template can be learned.");
            if (string.IsNullOrWhiteSpace(text.Text))
                return Fail("No text could be extracted from the document.");
            if (text.Text.Length > MaxTextLength)
                return Fail($"The extracted text has {text.Text.Length} characters, more than the limit of {MaxTextLength}.");

            logger.LogInformation("{DocumentId}: learning a template with {Model} (from {Sender}, \"{Subject}\", {Length} characters, up to {MaxAttempts} attempts)",
                doc.Id, ai.Description, doc.Source.Sender ?? "unknown sender", doc.Source.Subject, text.Text.Length, command.MaxAttempts);

            // A collect rule that names the document type (a monthly overview: Statement) tells the AI what to expect.
            var hint = command.Hint;
            if (CollectRule.FindMatch(await collectRules.ListAsync(ct), doc.Source) is { DocumentType: { } expectedType })
                hint = string.Join(" ", new[] { hint, $"The user collects these mails as {expectedType} documents." }.Where(h => !string.IsNullOrWhiteSpace(h)));

            var messages = new List<AiMessage>
            {
                new(AiRole.User, LearnTemplatePrompt.FirstMessage(text.Text, doc.Source.Sender, doc.Source.Subject, hint)),
            };

            IReadOnlyList<string> problems = [];
            for (var attempt = 1; attempt <= command.MaxAttempts; attempt++)
            {
                var answer = await ai.CompleteJsonAsync(new AiJsonRequest(LearnTemplatePrompt.System, messages, LearnTemplatePrompt.SchemaName, LearnTemplatePrompt.Schema), ct);
                messages.Add(new AiMessage(AiRole.Assistant, answer.Json));

                LearnTemplatePrompt.Response? response;
                try
                {
                    response = JsonSerializer.Deserialize<LearnTemplatePrompt.Response>(answer.Json, Json);
                }
                catch (JsonException ex)
                {
                    response = null;
                    logger.LogWarning(ex, "{DocumentId}: attempt {Attempt}/{MaxAttempts}: the AI's answer is not valid JSON", doc.Id, attempt, command.MaxAttempts);
                }

                if (response is null)
                {
                    problems = ["The answer was not valid JSON for the schema."];
                }
                else if (!response.IsInvoice)
                {
                    logger.LogInformation("{DocumentId}: the AI says this is not an invoice: {Reason}", doc.Id, response.Reason);
                    return Fail($"The AI says this is not an invoice: {response.Reason}", attempt);
                }
                else if (MissingRequired(response.Invoice) is { Count: > 0 } missing)
                {
                    // The AI read the document and found no such value; asking again does not put one there.
                    var problem = $"The AI found no {string.Join(" and ", missing)} in the document, and an invoice needs "
                        + (missing.Count == 1 ? "it" : "them") + ". If the value is there, point to it with a hint.";
                    logger.LogWarning("{DocumentId}: attempt {Attempt}/{MaxAttempts}: no {Fields} found in the document, giving up",
                        doc.Id, attempt, command.MaxAttempts, string.Join(", ", missing));
                    return Fail(problem, attempt);
                }
                else
                {
                    var template = ToTemplate(response.Template, DocumentTypeOf(response.DocumentType), doc);
                    problems = Verify(template, response.Invoice, text.Text, doc.Source.Sender);
                    if (problems.Count == 0)
                    {
                        var invoice = TemplateEngine.Parse(template, text.Text).Invoice with { Origin = $"template:{template.Id}" };
                        if (command.Save)
                        {
                            template = await templates.SaveAsync(template, ct);
                            invoice = invoice with { Origin = $"template:{template.Id}" };
                            await store.SaveResultAsync(doc, new ProcessingResult(ProcessingStatus.Parsed, template.Id, invoice, [], DateTimeOffset.UtcNow), ct);
                        }
                        logger.LogInformation("{DocumentId}: learned template {TemplateId} for {Vendor} in {Attempt}/{MaxAttempts} attempt(s){Saved}",
                            doc.Id, template.Id, template.VendorName, attempt, command.MaxAttempts, command.Save ? "" : " (dry run, not saved)");
                        return new Result(true, template, invoice, attempt, [], ai.Description);
                    }
                }

                logger.LogInformation("{DocumentId}: attempt {Attempt}/{MaxAttempts}: template {TemplateId} rejected, {Count} problem(s):{Problems}",
                    doc.Id, attempt, command.MaxAttempts, response?.Template.TemplateId ?? "(none)", problems.Count, Bullets(problems));
                messages.Add(new AiMessage(AiRole.User, LearnTemplatePrompt.Feedback(problems)));
            }

            logger.LogWarning("{DocumentId}: no valid template after {MaxAttempts} attempts; last problems:{Problems}",
                doc.Id, command.MaxAttempts, Bullets(problems));
            return new Result(false, null, null, command.MaxAttempts, problems, ai.Description);

            Result Fail(string problem, int attempts = 0) => new(false, null, null, attempts, [problem], ai.Description);
        }

        private static string Bullets(IEnumerable<string> lines) => string.Concat(lines.Select(l => "\n  - " + l));

        /// <summary>Required values the AI left empty, as JSON field names.</summary>
        internal static List<string> MissingRequired(LearnTemplatePrompt.ExtractedInvoice invoice) =>
            TemplateEngine.RequiredFields.Where(f => ExpectedValue(invoice, f) is null).Select(Camel).ToList();

        /// <summary>Invoice stays null, so templates of plain invoices look as they did before document types.</summary>
        internal static DocumentType? DocumentTypeOf(string? value) =>
            Enum.TryParse<DocumentType>(value, ignoreCase: true, out var type) && type != DocumentType.Invoice ? type : null;

        private ParsingTemplate ToTemplate(LearnTemplatePrompt.TemplateDraft draft, DocumentType? documentType, CollectedDocument doc) => new()
        {
            Id = draft.TemplateId,
            VendorName = draft.VendorName,
            DocumentType = documentType,
            CreatedAt = DateTimeOffset.UtcNow,
            CreatedBy = "ai:" + ai.Description,
            LearnedFrom = doc.Id,
            Match = draft.Match,
            Fields = WithoutEmptyStrings(draft.Fields),
        };

        /// <summary>The schema uses empty strings for "not set"; the stored template uses null.</summary>
        private static TemplateFields WithoutEmptyStrings(TemplateFields fields)
        {
            foreach (var (_, rule) in fields.All)
            {
                if (rule is null)
                    continue;
                rule.Pattern = NullIfEmpty(rule.Pattern);
                rule.Constant = NullIfEmpty(rule.Constant);
                rule.DateFormat = NullIfEmpty(rule.DateFormat);
                rule.Culture = NullIfEmpty(rule.Culture);
            }
            return fields;

            static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
        }
    }

    /// <summary>Applies the template and lists every way it fails to reproduce the AI's extraction.</summary>
    internal static IReadOnlyList<string> Verify(ParsingTemplate template, LearnTemplatePrompt.ExtractedInvoice expected, string text, string? sender)
    {
        var problems = new List<string>();

        foreach (var anchor in template.Match.RequiredText.Where(a => !text.Contains(a, StringComparison.OrdinalIgnoreCase)))
            problems.Add($"match.requiredText \"{anchor}\" does not appear in the text.");
        if (template.Match.RequiredText.Count == 0)
            problems.Add("match.requiredText is empty; at least one stable identifying string is required.");
        if (problems.Count == 0 && !TemplateEngine.Matches(template, text, sender))
            problems.Add($"The template does not match this document (sender {sender ?? "unknown"} vs. senderDomains).");

        foreach (var required in TemplateEngine.RequiredFields)
        {
            if (ExpectedValue(expected, required) is null)
                problems.Add($"invoice.{Camel(required)} is required but you returned null.");
        }

        var parsed = TemplateEngine.Parse(template, text);
        foreach (var field in parsed.Fields)
        {
            var want = ExpectedValue(expected, field.Field);
            if (want is null)
                continue;
            if (field.Field == nameof(TemplateFields.VendorName))
            {
                // Optional, and the AI may write the full legal name where the text shortens it ("Sky Deutschland Fern...").
                if (template.Fields.VendorName is not null && !SameVendor(field.Raw, want))
                    problems.Add($"fields.vendorName produced \"{field.Raw}\", expected \"{want}\" or a part of it.");
                continue;
            }
            if (field.Error is not null)
            {
                problems.Add($"fields.{Camel(field.Field)}: {field.Error} (expected \"{want}\").");
                continue;
            }
            if (!SameValue(field.Value, want))
                problems.Add($"fields.{Camel(field.Field)} produced \"{Format(field.Value)}\" from \"{field.Raw}\", expected \"{want}\".");
        }

        return problems;
    }

    private static string? ExpectedValue(LearnTemplatePrompt.ExtractedInvoice e, string field) => field switch
    {
        nameof(InvoiceData.VendorName) => e.VendorName,
        nameof(InvoiceData.InvoiceNumber) => e.InvoiceNumber,
        nameof(InvoiceData.InvoiceDate) => e.InvoiceDate,
        nameof(InvoiceData.DueDate) => e.DueDate,
        nameof(InvoiceData.NetAmount) => e.NetAmount,
        nameof(InvoiceData.TaxAmount) => e.TaxAmount,
        nameof(InvoiceData.GrossAmount) => e.GrossAmount,
        nameof(InvoiceData.Currency) => e.Currency,
        nameof(InvoiceData.CustomerNumber) => e.CustomerNumber,
        _ => null,
    } is { Length: > 0 } v ? v : null;

    private static bool SameValue(object? actual, string expected) => actual switch
    {
        DateOnly d => DateOnly.TryParseExact(expected, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var e) && d == e,
        decimal m => decimal.TryParse(expected, NumberStyles.Number, CultureInfo.InvariantCulture, out var e) && m == e,
        string s => Squash(s) == Squash(expected),
        _ => false,
    };

    /// <summary>The same vendor when one name contains the other, ignoring case, spaces and a trailing ellipsis.</summary>
    private static bool SameVendor(string? actual, string expected)
    {
        if (string.IsNullOrWhiteSpace(actual))
            return false;
        var a = Squash(actual).TrimEnd('.', '…');
        var e = Squash(expected).TrimEnd('.', '…');
        return a.Length > 0 && e.Length > 0 && (a.Contains(e) || e.Contains(a));
    }

    private static string Squash(string s) => new string(s.Where(c => !char.IsWhiteSpace(c)).ToArray()).ToUpperInvariant();

    private static string Format(object? value) => value switch
    {
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        decimal m => m.ToString(CultureInfo.InvariantCulture),
        _ => value?.ToString() ?? "",
    };

    private static string Camel(string name) => char.ToLowerInvariant(name[0]) + name[1..];
}
