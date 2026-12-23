using System.CommandLine;
using System.Text.Json;
using BillCrawler.Cli.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Learn = BillCrawler.Core.Features.Templates.LearnTemplate.LearnTemplate;
using List = BillCrawler.Core.Features.Templates.ListTemplates.ListTemplates;

namespace BillCrawler.Cli.Features.Templates;

public sealed class LearnTemplateCommand : ICliCommand
{
    public IReadOnlyList<string> Group => ["templates"];

    public Command Create(IServiceProvider services)
    {
        var id = new Argument<string>("document-id") { Description = "Document id as shown by `documents list`." };
        var hint = new Option<string?>("--hint") { Description = "Extra note for the AI, e.g. which total is the right one." };
        var attempts = new Option<int>("--attempts") { Description = "How often the AI may correct its template.", DefaultValueFactory = _ => 3 };
        var dryRun = new Option<bool>("--dry-run") { Description = "Show the template without saving it." };

        var command = new Command("learn", "Let the AI write a deterministic template for a document.") { id, hint, attempts, dryRun };
        command.SetAction(async (parse, ct) =>
        {
            var result = await services.GetRequiredService<Learn.Handler>().HandleAsync(
                new Learn.Command(parse.GetValue(id)!, parse.GetValue(hint), parse.GetValue(attempts), Save: !parse.GetValue(dryRun)), ct);

            Console.WriteLine($"Model: {result.Model}, attempts: {result.Attempts}");
            if (!result.Success)
            {
                Console.Error.WriteLine("No valid template:");
                foreach (var p in result.Problems)
                    Console.Error.WriteLine($"  - {p}");
                return 1;
            }

            Console.WriteLine(JsonSerializer.Serialize(result.Template, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
            var inv = result.Invoice!;
            Console.WriteLine($"Parsed: {inv.VendorName} | Nr {inv.InvoiceNumber} | {inv.InvoiceDate:yyyy-MM-dd} | {inv.GrossAmount} {inv.Currency}");
            Console.WriteLine(parse.GetValue(dryRun) ? "Dry run: template not saved." : $"Saved template '{result.Template!.Id}' (version {result.Template.Version}).");
            return 0;
        });
        return command;
    }
}

public sealed class ListTemplatesCommand : ICliCommand
{
    public IReadOnlyList<string> Group => ["templates"];

    public Command Create(IServiceProvider services)
    {
        var command = new Command("list", "List the stored parsing templates.");
        command.SetAction(async (_, ct) =>
        {
            var list = await services.GetRequiredService<List.Handler>().HandleAsync(ct);
            foreach (var t in list)
                Console.WriteLine($"{t.Id,-30} v{t.Version,-3} {t.VendorName,-30} {t.CreatedBy}");
            Console.WriteLine($"{list.Count} template(s).");
            return 0;
        });
        return command;
    }
}
