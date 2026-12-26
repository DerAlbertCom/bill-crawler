using System.CommandLine;
using BillCrawler.Cli.Hosting;
using BillCrawler.Core.Shared.Storage;
using Microsoft.Extensions.DependencyInjection;
using Export = BillCrawler.Core.Features.Documents.ExportDocuments.ExportDocuments;
using Import = BillCrawler.Core.Features.Documents.ImportDocument.ImportDocument;
using Invoice = BillCrawler.Core.Features.Documents.MarkInvoice.MarkInvoice;
using List = BillCrawler.Core.Features.Documents.ListDocuments.ListDocuments;
using NotInvoice = BillCrawler.Core.Features.Documents.MarkNotInvoice.MarkNotInvoice;
using Process = BillCrawler.Core.Features.Documents.ProcessDocuments.ProcessDocuments;
using ShowText = BillCrawler.Core.Features.Documents.ShowText.ShowText;

namespace BillCrawler.Cli.Features.Documents;

public sealed class ListDocumentsCommand : ICliCommand
{
    public IReadOnlyList<string> Group => ["documents"];

    public Command Create(IServiceProvider services)
    {
        var status = new Option<ProcessingStatus?>("--status") { Description = "Only documents in this state." };
        var command = new Command("list", "List stored documents and their processing state.") { status };
        command.SetAction(async (parse, ct) =>
        {
            var items = await services.GetRequiredService<List.Handler>().HandleAsync(new List.Query(parse.GetValue(status)), ct);
            foreach (var i in items)
                Console.WriteLine($"{i.Status,-13} {i.Id}{InvoiceLine.Format(i.Invoice, " -> ")}");
            Console.WriteLine($"{items.Count} document(s).");
            return 0;
        });
        return command;
    }
}

public sealed class ImportDocumentCommand : ICliCommand
{
    public IReadOnlyList<string> Group => ["documents"];

    public Command Create(IServiceProvider services)
    {
        var file = new Argument<FileInfo>("file") { Description = "PDF, image, XML or HTML file to import." };
        var sender = new Option<string?>("--sender") { Description = "Sender address or domain, used for template matching." };
        var command = new Command("import", "Import a local invoice file.") { file, sender };
        command.SetAction(async (parse, ct) =>
        {
            var info = parse.GetValue(file)!;
            var doc = await services.GetRequiredService<Import.Handler>().HandleAsync(
                new Import.Command(info.Name, Import.ContentTypeFor(info.Name), await File.ReadAllBytesAsync(info.FullName, ct), parse.GetValue(sender)), ct);
            Console.WriteLine($"Imported as {doc.Id}");
            return 0;
        });
        return command;
    }
}

public sealed class ExportDocumentsCommand : ICliCommand
{
    public IReadOnlyList<string> Group => ["documents"];

    public Command Create(IServiceProvider services)
    {
        var year = new Argument<int>("year") { Description = "Calendar year of the invoice dates." };
        var output = new Option<DirectoryInfo>("--output", "-o") { Description = "Folder to write to; gets {year}/{month}/{vendor}-{date}-{invoice no.}.pdf.", Required = true };
        var vendorFirst = new Option<bool>("--vendor-first") { Description = "Folders by vendor: {vendor}/{year}/{vendor}-{date}-{invoice no.}.pdf." };
        var overwrite = new Option<bool>("--overwrite") { Description = "Write files again that are already there." };
        var noImages = new Option<bool>("--no-images") { Description = "Don't load images from the web when printing HTML invoices; their servers then don't learn about it." };
        var command = new Command("export", "Export the invoices of a year as PDF: the original PDF, or the mail or XML made into one.") { year, output, vendorFirst, overwrite, noImages };
        command.SetAction(async (parse, ct) =>
        {
            var folder = parse.GetValue(output)!.FullName;
            var result = await services.GetRequiredService<Export.Handler>().HandleAsync(
                new Export.Command(parse.GetValue(year), folder, parse.GetValue(overwrite), !parse.GetValue(noImages), parse.GetValue(vendorFirst)), ct);
            Console.WriteLine($"{result.Copied + result.Printed + result.FromXml} invoice(s) written to {folder}: {result.Copied} original PDF, {result.Printed} made from HTML, {result.FromXml} for an XML without one.");
            if (result.XmlFiles > 0)
                Console.WriteLine($"{result.XmlFiles} e-invoice XML file(s) written next to their PDF.");
            if (result.Existing > 0)
                Console.WriteLine($"{result.Existing} already there and kept (--overwrite writes them again).");
            if (result.Duplicates > 0)
                Console.WriteLine($"{result.Duplicates} stored twice with the same file, exported once.");
            foreach (var problem in result.Problems)
                Console.Error.WriteLine($"Not exported: {problem}");
            return result.Problems.Count == 0 ? 0 : 1;
        });
        return command;
    }
}

public sealed class ShowTextCommand : ICliCommand
{
    public IReadOnlyList<string> Group => ["documents"];

    public Command Create(IServiceProvider services)
    {
        var id = new Argument<string>("document-id") { Description = "The document, as shown by `documents list`." };
        var command = new Command("text", "Print a document's text as templates see it (for writing or debugging templates).") { id };
        command.SetAction(async (parse, ct) =>
        {
            var text = await services.GetRequiredService<ShowText.Handler>().HandleAsync(new ShowText.Query(parse.GetValue(id)!), ct);
            if (text.NeedsOcr)
                Console.Error.WriteLine("Document has no text layer.");
            if (text.EmbeddedInvoiceXml is not null)
                Console.Error.WriteLine("Document contains e-invoice XML; it is read without templates.");
            Console.WriteLine(text.Text);
            return 0;
        });
        return command;
    }
}

public sealed class ProcessDocumentsCommand : ICliCommand
{
    public IReadOnlyList<string> Group => ["documents"];

    public Command Create(IServiceProvider services)
    {
        var id = new Option<string?>("--id") { Description = "Process only this document." };
        var reprocess = new Option<bool>("--reprocess") { Description = "Also process documents that already have a result." };
        var command = new Command("process", "Parse documents from e-invoice XML or with the stored templates (no AI).") { id, reprocess };
        command.SetAction(async (parse, ct) =>
        {
            var items = await services.GetRequiredService<Process.Handler>().HandleAsync(new Process.Command(parse.GetValue(id), parse.GetValue(reprocess)), ct);
            foreach (var i in items)
            {
                Console.WriteLine($"{i.Status,-13} {i.Id}");
                if (i.Invoice is not null)
                    Console.WriteLine($"              {InvoiceLine.Format(i.Invoice)}");
                foreach (var m in i.Messages)
                    Console.WriteLine($"              ! {m}");
            }
            Console.WriteLine($"{items.Count} document(s) processed.");
            return 0;
        });
        return command;
    }
}

public sealed class MarkNotInvoiceCommand : ICliCommand
{
    public IReadOnlyList<string> Group => ["documents"];

    public Command Create(IServiceProvider services)
    {
        var id = new Argument<string>("document-id") { Description = "Any file of the mail, as shown by `documents list`." };
        var sender = new Option<bool>("--rule-sender") { Description = "Also mark future mails from this sender address." };
        var domain = new Option<string?>("--rule-domain") { Description = "Also mark future mails from this domain (subdomains included)." };
        var subject = new Option<string?>("--rule-subject") { Description = "Only future mails whose subject contains this text." };
        var command = new Command("not-invoice", "Mark a mail (all its files) as not an invoice, optionally with a rule for future mails.")
            { id, sender, domain, subject };
        command.SetAction(async (parse, ct) =>
        {
            NotInvoice.RuleConditions? rule = null;
            if (parse.GetValue(sender) || parse.GetValue(domain) is not null || parse.GetValue(subject) is not null)
            {
                string? address = null;
                if (parse.GetValue(sender))
                {
                    var doc = await services.GetRequiredService<IDocumentStore>().GetAsync(parse.GetValue(id)!, ct);
                    address = doc?.Source.Sender;
                }
                rule = new NotInvoice.RuleConditions(address, parse.GetValue(domain), parse.GetValue(subject));
            }

            var result = await services.GetRequiredService<NotInvoice.Handler>().HandleAsync(new NotInvoice.Command(parse.GetValue(id)!, rule), ct);
            Console.WriteLine($"{result.Marked} file(s) marked as not an invoice.");
            if (result.Rule is not null)
                Console.WriteLine($"Saved rule '{result.Rule.Id}'; it also marked {result.AlsoMatched} file(s) of other mails.");
            return 0;
        });
        return command;
    }
}

public sealed class MarkInvoiceCommand : ICliCommand
{
    public IReadOnlyList<string> Group => ["documents"];

    public Command Create(IServiceProvider services)
    {
        var id = new Argument<string>("document-id") { Description = "Any file of the mail, as shown by `documents list`." };
        var command = new Command("is-invoice", "Take back \"not an invoice\" for a mail; rules no longer apply to it. Run `documents process` afterwards.") { id };
        command.SetAction(async (parse, ct) =>
        {
            var result = await services.GetRequiredService<Invoice.Handler>().HandleAsync(new Invoice.Command(parse.GetValue(id)!), ct);
            Console.WriteLine($"{result.Reset} file(s) reset to New.");
            return 0;
        });
        return command;
    }
}

internal static class InvoiceLine
{
    public static string Format(InvoiceData? inv, string prefix = "") => inv is null
        ? ""
        : $"{prefix}{inv.VendorName} | Nr {inv.InvoiceNumber} | {inv.InvoiceDate:yyyy-MM-dd} | {inv.GrossAmount} {inv.Currency} [{inv.Origin}]";
}
