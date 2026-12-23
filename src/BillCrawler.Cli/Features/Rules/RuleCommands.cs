using System.CommandLine;
using BillCrawler.Cli.Hosting;
using Microsoft.Extensions.DependencyInjection;
using BillCrawler.Core.Shared.Storage;
using AddCollect = BillCrawler.Core.Features.Rules.AddCollectRule.AddCollectRule;
using DeleteCollect = BillCrawler.Core.Features.Rules.DeleteCollectRule.DeleteCollectRule;
using ListCollect = BillCrawler.Core.Features.Rules.ListCollectRules.ListCollectRules;
using Delete = BillCrawler.Core.Features.Rules.DeleteRule.DeleteRule;
using List = BillCrawler.Core.Features.Rules.ListRules.ListRules;

namespace BillCrawler.Cli.Features.Rules;

public sealed class ListRulesCommand : ICliCommand
{
    public IReadOnlyList<string> Group => ["rules"];

    public Command Create(IServiceProvider services)
    {
        var command = new Command("list", "List the not-an-invoice rules (collect rules: `rules collect list`).");
        command.SetAction(async (_, ct) =>
        {
            var rules = await services.GetRequiredService<List.Handler>().HandleAsync(ct);
            foreach (var r in rules)
                Console.WriteLine($"{r.Id,-50} sender={r.Sender ?? "*"} domain={r.SenderDomain ?? "*"} subject={r.SubjectContains ?? "*"}");
            Console.WriteLine($"{rules.Count} rule(s).");
            return 0;
        });
        return command;
    }
}

public sealed class DeleteRuleCommand : ICliCommand
{
    public IReadOnlyList<string> Group => ["rules"];

    public Command Create(IServiceProvider services)
    {
        var id = new Argument<string>("rule-id") { Description = "Rule id as shown by `rules list`." };
        var command = new Command("delete", "Delete a not-an-invoice rule; the files it marked go back to New. Run `documents process` afterwards.") { id };
        command.SetAction(async (parse, ct) =>
        {
            var result = await services.GetRequiredService<Delete.Handler>().HandleAsync(new Delete.Command(parse.GetValue(id)!), ct);
            Console.WriteLine($"Rule deleted; {result.Reset} file(s) reset to New.");
            return 0;
        });
        return command;
    }
}

public sealed class AddCollectRuleCommand : ICliCommand
{
    public IReadOnlyList<string> Group => ["rules", "collect"];

    public Command Create(IServiceProvider services)
    {
        var sender = new Option<string?>("--sender") { Description = "Exact sender address." };
        var domain = new Option<string?>("--domain") { Description = "Sender domain; subdomains match too." };
        var subject = new Option<string?>("--subject") { Description = "Text the subject must contain." };
        var type = new Option<DocumentType?>("--type") { Description = "What the mails bring: Invoice, Receipt or Statement (a monthly overview)." };
        var command = new Command("add",
            "Collect mails the invoice keywords miss, e.g. `rules collect add --domain q-park.com --subject \"Übersicht der Parkvorgänge\" --type Statement`. " +
            "Then `mail fetch --since <date>` picks up older ones.") { sender, domain, subject, type };
        command.SetAction(async (parse, ct) =>
        {
            var rule = await services.GetRequiredService<AddCollect.Handler>().HandleAsync(
                new AddCollect.Command(parse.GetValue(sender), parse.GetValue(domain), parse.GetValue(subject), parse.GetValue(type)), ct);
            Console.WriteLine($"Collect rule {rule.Id} saved. Run `mail fetch --since <date>` to collect older mails like it.");
            return 0;
        });
        return command;
    }
}

public sealed class ListCollectRulesCommand : ICliCommand
{
    public IReadOnlyList<string> Group => ["rules", "collect"];

    public Command Create(IServiceProvider services)
    {
        var command = new Command("list", "List the collect rules.");
        command.SetAction(async (_, ct) =>
        {
            var rules = await services.GetRequiredService<ListCollect.Handler>().HandleAsync(ct);
            foreach (var r in rules)
                Console.WriteLine($"{r.Id,-50} sender={r.Sender ?? "*"} domain={r.SenderDomain ?? "*"} subject={r.SubjectContains ?? "*"} type={r.DocumentType?.ToString() ?? "-"}");
            Console.WriteLine($"{rules.Count} rule(s).");
            return 0;
        });
        return command;
    }
}

public sealed class DeleteCollectRuleCommand : ICliCommand
{
    public IReadOnlyList<string> Group => ["rules", "collect"];

    public Command Create(IServiceProvider services)
    {
        var id = new Argument<string>("rule-id") { Description = "Rule id as shown by `rules collect list`." };
        var command = new Command("delete", "Delete a collect rule; mails it collected stay stored.") { id };
        command.SetAction(async (parse, ct) =>
        {
            await services.GetRequiredService<DeleteCollect.Handler>().HandleAsync(new DeleteCollect.Command(parse.GetValue(id)!), ct);
            Console.WriteLine("Collect rule deleted.");
            return 0;
        });
        return command;
    }
}
