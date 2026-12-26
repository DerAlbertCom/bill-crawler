using System.Security.Cryptography;
using BillCrawler.Core.Shared.EInvoices;
using BillCrawler.Core.Shared.Pdf;
using BillCrawler.Core.Shared.Storage;

namespace BillCrawler.Core.Features.Documents.ExportDocuments;

/// <summary>
/// Slice: write the invoices of one calendar year (by invoice date) as PDF files into a folder, named by
/// <see cref="ExportFileName"/>. The original PDF is copied; an invoice that only exists as HTML is printed to PDF.
/// An e-invoice XML delivered next to the PDF is copied too; one inside the PDF stays there. An e-invoice that only exists as XML is exported as XML and as a PDF: the one inside the XML, or a page made from its data.
/// Documents without a parsed invoice are left out.
/// </summary>
public static class ExportDocuments
{
    /// <param name="Overwrite">Write files again that are already there.</param>
    /// <param name="LoadImages">Load the images HTML invoices link to. This contacts the senders' servers.</param>
    /// <param name="VendorFirst">Folders by vendor and year instead of year and month.</param>
    public sealed record Command(int Year, string Folder, bool Overwrite = false, bool LoadImages = true, bool VendorFirst = false);

    /// <param name="Copied">Original PDFs written.</param>
    /// <param name="Printed">PDFs made from HTML.</param>
    /// <param name="FromXml">PDFs made for (or taken out of) an e-invoice XML that came without one.</param>
    /// <param name="XmlFiles">E-invoice XML files written next to their PDF.</param>
    /// <param name="Existing">Files that were there already.</param>
    /// <param name="Duplicates">Invoices stored more than once with the same file.</param>
    /// <param name="Problems">Invoices that could not be exported.</param>
    public sealed record Result(int Copied, int Printed, int FromXml, int XmlFiles, int Existing, int Duplicates, IReadOnlyList<string> Problems);

    /// <summary>One file to export with the invoice it is about.</summary>
    /// <param name="Xml">The invoice's separate e-invoice XML; the same as <paramref name="File"/> when there is nothing else.</param>
    public sealed record Export(CollectedDocument File, InvoiceData Invoice, CollectedDocument? Xml = null);

    public sealed class Handler(IDocumentStore store, IHtmlPdfPrinter printer) : IHandler
    {
        public async Task<Result> HandleAsync(Command command, CancellationToken ct)
        {
            if (command.Year is < 1 or > 9999)
                throw new ArgumentException($"{command.Year} is not a year.");

            // All documents: an invoice can arrive long after its date.
            var files = new List<(CollectedDocument Doc, ProcessingResult? Result)>();
            await foreach (var doc in store.ListAsync(ct))
                files.Add((doc, await store.GetResultAsync(doc, ct)));

            var problems = new List<string>();
            var exports = new List<Export>();
            foreach (var entry in files.GroupBy(f => SourceInfo.EntryIdOf(f.Doc.Source)))
            {
                var chosen = Choose(entry.ToList());
                if (chosen.Count == 0 && entry.FirstOrDefault(f => IsInvoiceOf(f.Result, command.Year)) is { Doc: not null } unusable)
                    problems.Add($"{unusable.Doc.Id}: there is no PDF, HTML or XML of this invoice.");
                exports.AddRange(chosen.Where(e => e.Invoice.InvoiceDate?.Year == command.Year));
            }

            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // One folder for "Seeger" and "SEEGER": on Windows and macOS they are the same.
            var folders = command.VendorFirst && Directory.Exists(command.Folder)
                ? Directory.GetDirectories(command.Folder).Select(d => Path.GetFileName(d)!).Order(StringComparer.Ordinal).ToHashSet(StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int copied = 0, printed = 0, fromXml = 0, xmlFiles = 0, existing = 0, duplicates = 0;
            IHtmlPdfSession? session = null;
            try
            {
                // Ignoring case, as Windows and macOS do. The order is fixed so that a second run gives the same names.
                foreach (var sameName in exports.GroupBy(e => ExportFileName.For(e.Invoice), StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.Ordinal))
                {
                    var contents = new HashSet<string>();
                    // With XML first: of two entries with the same PDF only the first is exported.
                    foreach (var export in sameName.OrderBy(e => e.Xml is null).ThenBy(e => e.File.Source.ReceivedAt).ThenBy(e => e.File.Id, StringComparer.Ordinal))
                    {
                        ct.ThrowIfCancellationRequested();
                        try
                        {
                            var content = await File.ReadAllBytesAsync(export.File.FilePath, ct);
                            if (!contents.Add(Convert.ToHexString(SHA256.HashData(content))))
                            {
                                duplicates++;
                                continue;
                            }

                            var copy = 1;
                            string name;
                            while (!used.Add(name = ExportFileName.For(export.Invoice, copy, command.VendorFirst)))
                                copy++;
                            var parts = name.Split('/');
                            if (command.VendorFirst && !folders.Add(parts[0]) && folders.TryGetValue(parts[0], out var spelling))
                                parts[0] = spelling;
                            var path = Path.Combine([command.Folder, .. parts]);
                            var xmlPath = Path.ChangeExtension(path, ".xml");
                            if (export.Xml is not null && (command.Overwrite || !File.Exists(xmlPath)))
                            {
                                await WriteAsync(xmlPath, await File.ReadAllBytesAsync(export.Xml.FilePath, ct), ct);
                                xmlFiles++;
                            }
                            if (File.Exists(path) && !command.Overwrite)
                            {
                                existing++;
                                continue;
                            }

                            var isXml = export.File.Kind == DocumentKind.EInvoiceXml;
                            var isPdf = export.File.Kind == DocumentKind.Pdf;
                            if (!isPdf)
                            {
                                var text = await File.ReadAllTextAsync(export.File.FilePath, ct);
                                var invoice = isXml ? EInvoiceDocument.Read(text) : null;
                                if (isXml && invoice is null)
                                {
                                    problems.Add($"{export.File.Id}: the XML is not a readable e-invoice; exported without a PDF.");
                                    continue;
                                }
                                if (invoice?.OriginalPdf() is { } original)
                                    content = original;
                                else
                                {
                                    session ??= await printer.StartAsync(command.LoadImages, ct);
                                    content = await session.PrintAsync(invoice is null ? text : EInvoiceHtml.Render(invoice), ct);
                                }
                            }
                            await WriteAsync(path, content, ct);
                            if (isPdf)
                                copied++;
                            else if (isXml)
                                fromXml++;
                            else
                                printed++;
                        }
                        catch (FileNotFoundException)
                        {
                            problems.Add($"{export.File.Id}: the file is missing.");
                        }
                    }
                }
            }
            finally
            {
                if (session is not null)
                    await session.DisposeAsync();
            }
            return new Result(copied, printed, fromXml, xmlFiles, existing, duplicates, problems);
        }

        /// <summary>Through a temporary file, so that an interrupted export leaves no half PDF that counts as existing.</summary>
        private static async Task WriteAsync(string path, byte[] content, CancellationToken ct)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + ".tmp";
            try
            {
                await File.WriteAllBytesAsync(temporary, content, ct);
                File.Move(temporary, path, overwrite: true);
            }
            finally
            {
                File.Delete(temporary);
            }
        }
    }

    private static bool IsInvoiceOf(ProcessingResult? result, int year) =>
        result is { Status: ProcessingStatus.Parsed, Invoice.InvoiceDate: { } date } && date.Year == year;

    /// <summary>
    /// The files of one entry (a mail with its attachments and joined receipts) to export: every parsed PDF, otherwise the
    /// PDF that came with a parsed e-invoice XML, otherwise that XML, otherwise the parsed HTML. Terms, tickets and the payment receipt
    /// joined to an invoice are left out. A parsed XML goes along with the PDF of its invoice.
    /// </summary>
    public static IReadOnlyList<Export> Choose(IReadOnlyList<(CollectedDocument Doc, ProcessingResult? Result)> entry)
    {
        var parsed = entry
            .Where(f => f.Result is { Status: ProcessingStatus.Parsed, Invoice.InvoiceDate: not null })
            .Select(f => new Export(f.Doc, f.Result!.Invoice!))
            .OrderBy(e => e.File.Source.JoinedTo is not null)
            .ToList();
        // A joined receipt only counts when nothing else of the entry was parsed.
        if (parsed.Any(e => e.File.Source.JoinedTo is null))
            parsed.RemoveAll(e => e.File.Source.JoinedTo is not null);

        var pdfs = parsed.Where(e => e.File.Kind == DocumentKind.Pdf).ToList();
        var xmls = parsed.Where(e => e.File.Kind == DocumentKind.EInvoiceXml).ToList();
        if (pdfs.Count > 0)
        {
            foreach (var xml in xmls)
            {
                var index = pdfs.FindIndex(p => p.Xml is null && p.Invoice.InvoiceNumber is not null
                    && string.Equals(p.Invoice.InvoiceNumber, xml.Invoice.InvoiceNumber, StringComparison.OrdinalIgnoreCase));
                // One of each is one invoice, even when the PDF's number was read differently.
                if (index < 0 && pdfs.Count == 1 && xmls.Count == 1)
                    index = 0;
                if (index >= 0)
                    pdfs[index] = pdfs[index] with { Xml = xml.File };
                else
                    pdfs.Add(xml with { Xml = xml.File });
            }
            return pdfs;
        }

        if (xmls.Count > 1)
            return xmls.SelectMany(x => WithPdf(x, requireNumber: true)).ToList();
        if (xmls.Count == 1)
            return WithPdf(xmls[0], requireNumber: false);

        return parsed.Where(e => e.File.Kind is DocumentKind.Html or DocumentKind.MailBody).ToList();

        IReadOnlyList<Export> WithPdf(Export xml, bool requireNumber)
        {
            // The invoice's PDF can come unparsed: the XML had the data already.
            var candidates = entry.Select(f => f.Doc).Where(d => d.Kind == DocumentKind.Pdf && d.Source.JoinedTo is null).ToList();
            var named = candidates.Where(d => xml.Invoice.InvoiceNumber is { Length: > 0 } number && d.FileName.Contains(number, StringComparison.OrdinalIgnoreCase)).ToList();
            if (named.Count == 0 && !requireNumber)
                named = candidates.Where(d => d.FileName.Contains("rechnung", StringComparison.OrdinalIgnoreCase) || d.FileName.Contains("invoice", StringComparison.OrdinalIgnoreCase)).ToList();
            if (named.Count == 0 && !requireNumber)
                named = candidates;
            return named.Count > 0
                ? named.Select((d, i) => new Export(d, xml.Invoice, i == 0 ? xml.File : null)).ToList()
                : [xml with { Xml = xml.File }];
        }
    }
}
