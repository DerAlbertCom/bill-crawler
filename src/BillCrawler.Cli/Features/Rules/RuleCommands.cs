using System.CommandLine;
using BillCrawler.Cli.Hosting;
using Microsoft.Extensions.DependencyInjection;
using BillCrawler.Core.Shared.Storage;
using AddCollect = BillCrawler.Core.Features.Rules.AddCollectRule.AddCollectRule;
using DeleteCollect = BillCrawler.Core.Features.Rules.DeleteCollectRule.DeleteCollectRule;
using ListCollect = BillCrawler.Core.Features.Rules.ListCollectRules.ListCollectRules;
using Update = BillCrawler.Core.Features.Rules.UpdateRule.UpdateRule;
using UpdateCollect = BillCrawler.Core.Features.Rules.UpdateCollectRule.UpdateCollectRule;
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

/// <summary>Options for changing a rule's conditions: an option left out keeps the value, an empty one ("") clears it.</summary>
internal sealed class ConditionOptions
{
    public Option<string?> Sender { get; } = new("--sender") { Description = "Exact sender address (\"\" clears it)." };
    public Option<string?> Domain { get; } = new("--domain") { Description = "Sender domain; subdomains match too (\"\" clears it)." };
    public Option<string?> Subject { get; } = new("--subject") { Description = "Text the subject must contain (\"\" clears it)." };

    public void AddTo(Command command)
    {
        command.Options.Add(Sender);
        command.Options.Add(Domain);
        command.Options.Add(Subject);
    }

    /// <summary>The new value: the option's when given, otherwise the current one.</summary>
    public static string? Pick(ParseResult parse, Option<string?> option, string? current) =>
        parse.GetResult(option) is null ? current : parse.GetValue(option);
}

public sealed class UpdateRuleCommand : ICliCommand
{
    public IReadOnlyList<string> Group => ["rules"];

    public Command Create(IServiceProvider services)
    {
        var id = new Argument<string>("rule-id") { Description = "Rule id as shown by `rules list`." };
        var conditions = new ConditionOptions();
        var command = new Command("edit", "Change a not-an-invoice rule's conditions. Options left out keep their value. Run `documents process` afterwards.") { id };
        conditions.AddTo(command);
        command.SetAction(async (parse, ct) =>
        {
            var ruleId = parse.GetValue(id)!;
            var current = (await services.GetRequiredService<List.Handler>().HandleAsync(ct)).FirstOrDefault(r => r.Id == ruleId)
                ?? throw new KeyNotFoundException($"Rule '{ruleId}' not found.");
            var result = await services.GetRequiredService<Update.Handler>().HandleAsync(new Update.Command(ruleId,
                ConditionOptions.Pick(parse, conditions.Sender, current.Sender),
                ConditionOptions.Pick(parse, conditions.Domain, current.SenderDomain),
                ConditionOptions.Pick(parse, conditions.Subject, current.SubjectContains)), ct);
            Console.WriteLine($"Rule changed; {result.Reset} file(s) reset to New, {result.Marked} file(s) marked. Run `documents process`.");
            return 0;
        });
        return command;
    }
}

public sealed class UpdateCollectRuleCommand : ICliCommand
{
    public IReadOnlyList<string> Group => ["rules", "collect"];

    public Command Create(IServiceProvider services)
    {
        var id = new Argument<string>("rule-id") { Description = "Rule id as shown by `rules collect list`." };
        var conditions = new ConditionOptions();
        var type = new Option<string?>("--type") { Description = "Invoice, Receipt or Statement (\"\" clears it)." };
        var command = new Command("edit", "Change a collect rule. Options left out keep their value.") { id, type };
        conditions.AddTo(command);
        command.SetAction(async (parse, ct) =>
        {
            var ruleId = parse.GetValue(id)!;
            var current = (await services.GetRequiredService<ListCollect.Handler>().HandleAsync(ct)).FirstOrDefault(r => r.Id == ruleId)
                ?? throw new KeyNotFoundException($"Collect rule '{ruleId}' not found.");
            var typeText = ConditionOptions.Pick(parse, type, current.DocumentType?.ToString());
            DocumentType? documentType = string.IsNullOrWhiteSpace(typeText) ? null
                : Enum.TryParse<DocumentType>(typeText, ignoreCase: true, out var t) ? t
                : throw new ArgumentException($"--type must be Invoice, Receipt or Statement, not '{typeText}'.");
            await services.GetRequiredService<UpdateCollect.Handler>().HandleAsync(new UpdateCollect.Command(ruleId,
                ConditionOptions.Pick(parse, conditions.Sender, current.Sender),
                ConditionOptions.Pick(parse, conditions.Domain, current.SenderDomain),
                ConditionOptions.Pick(parse, conditions.Subject, current.SubjectContains), documentType), ct);
            Console.WriteLine("Collect rule changed.");
            return 0;
        });
        return command;
    }
}
