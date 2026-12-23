using System.CommandLine;
using BillCrawler.Cli.Hosting;
using BillCrawler.Core.Shared.Storage;
using Microsoft.Extensions.DependencyInjection;
using Import = BillCrawler.Core.Features.Documents.ImportDocument.ImportDocument;
using List = BillCrawler.Core.Features.Documents.ListDocuments.ListDocuments;
using Process = BillCrawler.Core.Features.Documents.ProcessDocuments.ProcessDocuments;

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

internal static class InvoiceLine
{
    public static string Format(InvoiceData? inv, string prefix = "") => inv is null
        ? ""
        : $"{prefix}{inv.VendorName} | Nr {inv.InvoiceNumber} | {inv.InvoiceDate:yyyy-MM-dd} | {inv.GrossAmount} {inv.Currency} [{inv.Origin}]";
}
