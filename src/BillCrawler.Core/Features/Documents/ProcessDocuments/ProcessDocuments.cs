using BillCrawler.Core.Shared.EInvoices;
using BillCrawler.Core.Shared.Storage;
using BillCrawler.Core.Shared.Templates;
using BillCrawler.Core.Shared.Text;
using Microsoft.Extensions.Logging;

namespace BillCrawler.Core.Features.Documents.ProcessDocuments;

/// <summary>
/// Slice: parse stored documents without any AI. Structured e-invoice data (ZUGFeRD / Factur-X / XRechnung)
/// is read first; otherwise the deterministic templates are applied. Documents without a matching template
/// end up as <see cref="ProcessingStatus.NeedsTemplate"/>.
/// </summary>
public static class ProcessDocuments
{
    /// <param name="DocumentId">One document; null processes all documents.</param>
    /// <param name="Reprocess">Also process documents that already have a result (e.g. after a template changed).</param>
    public sealed record Command(string? DocumentId = null, bool Reprocess = false);

    public sealed record Item(string Id, ProcessingStatus Status, string? TemplateId, InvoiceData? Invoice, IReadOnlyList<string> Messages);

    public sealed class Handler(IDocumentStore store, ITemplateStore templates, ITextExtractor extractor, ILogger<Handler> logger) : IHandler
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
            var results = new List<Item>();

            foreach (var doc in all)
            {
                if (!command.Reprocess && command.DocumentId is null && await store.GetResultAsync(doc, ct) is { Status: not ProcessingStatus.New })
                    continue;
                if (command.DocumentId is null && IsCoveringMailBody(doc, all))
                    continue;

                var result = await ProcessAsync(doc, templateList, ct);
                await store.SaveResultAsync(doc, result, ct);
                results.Add(new Item(doc.Id, result.Status, result.TemplateId, result.Invoice, result.Messages));
                logger.LogInformation("{Id}: {Status}", doc.Id, result.Status);
            }

            // Siblings of a single document are not loaded, so this needs the full run (which the UI does after learning).
            if (command.DocumentId is null)
                results.AddRange(await CoverSiblingsAsync(all, ct));
            return results;
        }

        /// <summary>Once one file of a mail is parsed, the other files of that mail need no template.</summary>
        private async Task<List<Item>> CoverSiblingsAsync(List<CollectedDocument> all, CancellationToken ct)
        {
            var covered = new List<Item>();
            foreach (var group in all.GroupBy(d => d.Source))
            {
                var files = new List<(CollectedDocument Doc, ProcessingStatus Status)>();
                foreach (var doc in group)
                    files.Add((doc, (await store.GetResultAsync(doc, ct))?.Status ?? ProcessingStatus.New));

                foreach (var (doc, invoiceFile) in ToCover(files))
                {
                    var result = new ProcessingResult(ProcessingStatus.Covered, null, null,
                        [$"The invoice of this mail was found in {invoiceFile.FileName}."], DateTimeOffset.UtcNow);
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

        private async Task<ProcessingResult> ProcessAsync(CollectedDocument doc, IReadOnlyList<ParsingTemplate> templateList, CancellationToken ct)
        {
            var text = await extractor.ExtractAsync(doc, ct);

            if (text.EmbeddedInvoiceXml is { } xml && EInvoiceXmlReader.TryRead(xml, out var eInvoice))
            {
                var missing = MissingRequired(eInvoice);
                return new ProcessingResult(missing.Count == 0 ? ProcessingStatus.Parsed : ProcessingStatus.ParseFailed,
                    null, eInvoice, missing.Select(m => $"{m}: missing in e-invoice XML").ToList(), DateTimeOffset.UtcNow);
            }

            if (text.NeedsOcr)
                return new ProcessingResult(ProcessingStatus.NeedsOcr, null, null, ["Document has no text layer; OCR is not implemented yet."], DateTimeOffset.UtcNow);

            var template = TemplateEngine.FindTemplate(templateList, text.Text, doc.Source.Sender);
            if (template is null)
                return new ProcessingResult(ProcessingStatus.NeedsTemplate, null, null, ["No template matches this document."], DateTimeOffset.UtcNow);

            var parsed = TemplateEngine.Parse(template, text.Text);
            var errors = parsed.Errors.Select(e => $"{e.Field}: {e.Error}").ToList();
            var requiredMissing = parsed.Errors.Any(e => TemplateEngine.RequiredFields.Contains(e.Field));
            return new ProcessingResult(
                requiredMissing ? ProcessingStatus.ParseFailed : ProcessingStatus.Parsed,
                template.Id, parsed.Invoice with { Origin = $"template:{template.Id}" }, errors, DateTimeOffset.UtcNow);
        }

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
