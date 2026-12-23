using System.CommandLine;
using BillCrawler.Cli.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Delete = BillCrawler.Core.Features.Rules.DeleteRule.DeleteRule;
using List = BillCrawler.Core.Features.Rules.ListRules.ListRules;

namespace BillCrawler.Cli.Features.Rules;

public sealed class ListRulesCommand : ICliCommand
{
    public IReadOnlyList<string> Group => ["rules"];

    public Command Create(IServiceProvider services)
    {
        var command = new Command("list", "List the not-an-invoice rules.");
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
