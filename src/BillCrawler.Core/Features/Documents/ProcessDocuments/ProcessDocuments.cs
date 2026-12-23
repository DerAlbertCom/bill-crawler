using BillCrawler.Core.Shared.Classification;
using BillCrawler.Core.Shared.EInvoices;
using BillCrawler.Core.Shared.Storage;
using BillCrawler.Core.Shared.Templates;
using BillCrawler.Core.Shared.Text;
using Microsoft.Extensions.Logging;

namespace BillCrawler.Core.Features.Documents.ProcessDocuments;

/// <summary>
/// Slice: parse stored documents without any AI. Structured e-invoice data (ZUGFeRD / Factur-X / XRechnung)
/// is read first; otherwise the deterministic templates are applied. Documents without e-invoice data and without a
/// matching template end up as <see cref="ProcessingStatus.NeedsTemplate"/>, unless a not-an-invoice rule matches their
/// sender or subject (then <see cref="ProcessingStatus.NotInvoice"/>). Rules never override e-invoice data or a matching
/// template. Items the user marked keep the user's decision.
/// </summary>
public static class ProcessDocuments
{
    /// <param name="DocumentId">One document; null processes all documents.</param>
    /// <param name="Reprocess">Also process documents that already have a result (e.g. after a template changed).</param>
    public sealed record Command(string? DocumentId = null, bool Reprocess = false);

    public sealed record Item(string Id, ProcessingStatus Status, string? TemplateId, InvoiceData? Invoice, IReadOnlyList<string> Messages);

    public sealed class Handler(IDocumentStore store, ITemplateStore templates, INotInvoiceRuleStore rules, ITextExtractor extractor, ILogger<Handler> logger) : IHandler
    {
        public async Task<IReadOnlyList<Item>> HandleAsync(Command command, CancellationToken ct)
        {
            var all = new List<CollectedDocument>();
            if (command.DocumentId is { } id)
            {
                all.Add(await store.GetAsync(id, ct) ?? throw new KeyNotFoundException($"Document '{id}' not found."));
            }
            else
            {
                await foreach (var doc in store.ListAsync(ct))
                    all.Add(doc);
            }

            var templateList = await templates.ListAsync(ct);
            var ruleList = await rules.ListAsync(ct);
            var results = new List<Item>();

            foreach (var doc in all)
            {
                var existing = await store.GetResultAsync(doc, ct);
                // The user's "not an invoice" stands until the user takes it back.
                if (existing?.Mark == UserMark.NotInvoice)
                    continue;
                if (!command.Reprocess && command.DocumentId is null && existing is { Status: not ProcessingStatus.New })
                    continue;

                var markedInvoice = existing?.Mark == UserMark.Invoice;
                var rule = markedInvoice ? null : NotInvoiceRule.FindMatch(ruleList, doc.Source);
                ProcessingResult result;
                if (command.DocumentId is null && IsCoveringMailBody(doc, all))
                {
                    // The attachments decide; the body only needs the rule's verdict so the whole mail shows as not an invoice.
                    if (rule is null)
                        continue;
                    result = NotInvoiceBy(rule);
                }
                else
                {
                    result = await ProcessAsync(doc, templateList, rule, ct);
                }
                if (markedInvoice)
                    result = result with { Mark = UserMark.Invoice };

                await store.SaveResultAsync(doc, result, ct);
                results.Add(new Item(doc.Id, result.Status, result.TemplateId, result.Invoice, result.Messages));
                logger.LogInformation("{Id}: {Status}", doc.Id, result.Status);
            }

            // Siblings of a single document are not loaded, so this needs the full run (which the UI does after learning).
            if (command.DocumentId is null)
            {
                results.AddRange(await CoverSiblingsAsync(all, ct));
                await JoinPaymentReceiptsAsync(all, ct);
            }
            return results;
        }

        /// <summary>
        /// Joins a payment receipt (PayPal) into the merchant's invoice for the same payment (<see cref="PaymentReceiptMatcher"/>),
        /// so the two show as one entry and the amount is counted once.
        /// </summary>
        private async Task JoinPaymentReceiptsAsync(List<CollectedDocument> all, CancellationToken ct)
        {
            var entries = new List<PaymentReceiptMatcher.Entry>();
            foreach (var group in all.GroupBy(d => d.Source))
            {
                var parsed = new List<(CollectedDocument Doc, InvoiceData Invoice)>();
                var markedNotInvoice = false;
                foreach (var doc in group)
                {
                    var result = await store.GetResultAsync(doc, ct);
                    markedNotInvoice |= result?.Mark == UserMark.NotInvoice;
                    if (result is { Status: ProcessingStatus.Parsed, Invoice: { } invoice })
                        parsed.Add((doc, invoice));
                }
                if (markedNotInvoice || parsed.Count == 0)
                    continue;
                // The invoice file's figures beat the mail body's.
                var best = parsed.OrderBy(p => p.Doc.Kind == DocumentKind.MailBody).First();
                entries.Add(new PaymentReceiptMatcher.Entry(group.Key, best.Invoice));
            }

            foreach (var (receipt, invoice) in PaymentReceiptMatcher.Match(entries))
            {
                await store.UpdateSourceAsync(receipt with { JoinedTo = SourceInfo.GroupIdOf(invoice) }, ct);
                logger.LogInformation("Joined the receipt \"{Receipt}\" into \"{Invoice}\" of {Received:d}", receipt.Subject, invoice.Subject, invoice.ReceivedAt);
            }
        }

        /// <summary>Once one file of a mail is parsed, the other files of that mail need no template.</summary>
        private async Task<List<Item>> CoverSiblingsAsync(List<CollectedDocument> all, CancellationToken ct)
        {
            var covered = new List<Item>();
            foreach (var group in all.GroupBy(d => d.Source))
            {
                var files = new List<(CollectedDocument Doc, ProcessingStatus Status)>();
                var marks = new Dictionary<CollectedDocument, UserMark?>();
                foreach (var doc in group)
                {
                    var existing = await store.GetResultAsync(doc, ct);
                    files.Add((doc, existing?.Status ?? ProcessingStatus.New));
                    marks[doc] = existing?.Mark;
                }

                foreach (var (doc, invoiceFile) in ToCover(files))
                {
                    var result = new ProcessingResult(ProcessingStatus.Covered, null, null,
                        [$"The invoice of this mail was found in {invoiceFile.FileName}."], DateTimeOffset.UtcNow, Mark: marks[doc]);
                    await store.SaveResultAsync(doc, result, ct);
                    covered.Add(new Item(doc.Id, result.Status, null, null, result.Messages));
                    logger.LogInformation("{Id}: {Status} by {InvoiceFile}", doc.Id, result.Status, invoiceFile.FileName);
                }
            }
            return covered;
        }

        /// <summary>The files of one source item that are not parsed while a sibling is, each with that parsed sibling.</summary>
        public static IEnumerable<(CollectedDocument Doc, CollectedDocument InvoiceFile)> ToCover(
            IReadOnlyList<(CollectedDocument Doc, ProcessingStatus Status)> files)
        {
            var invoiceFile = files.FirstOrDefault(f => f.Status == ProcessingStatus.Parsed).Doc;
            if (invoiceFile is null)
                return [];
            return files
                .Where(f => f.Status is not (ProcessingStatus.Parsed or ProcessingStatus.Covered))
                .Select(f => (f.Doc, invoiceFile));
        }

        private async Task<ProcessingResult> ProcessAsync(CollectedDocument doc, IReadOnlyList<ParsingTemplate> templateList, NotInvoiceRule? rule, CancellationToken ct)
        {
            var text = await extractor.ExtractAsync(doc, ct);

            if (text.EmbeddedInvoiceXml is { } xml && EInvoiceXmlReader.TryRead(xml, out var eInvoice))
            {
                var missing = MissingRequired(eInvoice);
                return new ProcessingResult(missing.Count == 0 ? ProcessingStatus.Parsed : ProcessingStatus.ParseFailed,
                    null, eInvoice, missing.Select(m => $"{m}: missing in e-invoice XML").ToList(), DateTimeOffset.UtcNow);
            }

            // Embedded e-invoice data or a matching template proves an invoice, so a rule only decides for everything else:
            // a sender can send newsletters and invoices, and a rule for the sender must not hide its invoices.
            var attempt = text.NeedsOcr ? null : TemplateEngine.ParseBest(templateList, text.Text, doc.Source.Sender);
            if (attempt is null && rule is not null)
                return NotInvoiceBy(rule);

            if (text.NeedsOcr)
                return new ProcessingResult(ProcessingStatus.NeedsOcr, null, null, ["Document has no text layer; OCR is not implemented yet."], DateTimeOffset.UtcNow);

            if (attempt is null)
                return new ProcessingResult(ProcessingStatus.NeedsTemplate, null, null, ["No template matches this document."], DateTimeOffset.UtcNow);

            var (template, parsed, candidates) = attempt;
            var errors = parsed.Errors.Select(e => $"{e.Field}: {e.Error}").ToList();
            var requiredMissing = attempt.RequiredMissing > 0;
            if (requiredMissing && candidates.Count > 1)
                errors.Add($"Also tried: {string.Join(", ", candidates.Where(c => c != template).Select(c => c.Id))}.");
            return new ProcessingResult(
                requiredMissing ? ProcessingStatus.ParseFailed : ProcessingStatus.Parsed,
                template.Id, parsed.Invoice with { Origin = $"template:{template.Id}" }, errors, DateTimeOffset.UtcNow);
        }

        private static ProcessingResult NotInvoiceBy(NotInvoiceRule rule) =>
            new(ProcessingStatus.NotInvoice, null, null, [$"Not an invoice by rule '{rule.Id}'."], DateTimeOffset.UtcNow, RuleId: rule.Id);

        private static List<string> MissingRequired(InvoiceData invoice)
        {
            var missing = new List<string>();
            if (string.IsNullOrWhiteSpace(invoice.InvoiceNumber)) missing.Add(nameof(InvoiceData.InvoiceNumber));
            if (invoice.InvoiceDate is null) missing.Add(nameof(InvoiceData.InvoiceDate));
            if (invoice.GrossAmount is null) missing.Add(nameof(InvoiceData.GrossAmount));
            return missing;
        }

        /// <summary>A mail body is only the invoice itself when the mail brought no PDF, image or XML along.</summary>
        private static bool IsCoveringMailBody(CollectedDocument doc, List<CollectedDocument> all) =>
            doc.Kind == DocumentKind.MailBody &&
            all.Any(o => o.Source == doc.Source && o.Kind is DocumentKind.Pdf or DocumentKind.Image or DocumentKind.EInvoiceXml);
    }
}
