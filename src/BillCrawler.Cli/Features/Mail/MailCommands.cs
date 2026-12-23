using System.CommandLine;
using BillCrawler.Cli.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Fetch = BillCrawler.Core.Features.Mail.FetchInvoices.FetchInvoices;
using Login = BillCrawler.Core.Features.Mail.Login.Login;

namespace BillCrawler.Cli.Features.Mail;

public sealed class LoginCommand : ICliCommand
{
    public IReadOnlyList<string> Group => ["mail"];

    public Command Create(IServiceProvider services)
    {
        var command = new Command("login", "Sign in to the Office 365 mailbox (device code). Needed once; the sign-in is cached.");
        command.SetAction(async (_, ct) =>
        {
            var user = await services.GetRequiredService<Login.Handler>().HandleAsync(message =>
            {
                Console.WriteLine(message);
                return Task.CompletedTask;
            }, ct);
            Console.WriteLine($"Signed in as {user}.");
            return 0;
        });
        return command;
    }
}

public sealed class FetchInvoicesCommand : ICliCommand
{
    public IReadOnlyList<string> Group => ["mail"];

    public Command Create(IServiceProvider services)
    {
        var since = new Option<DateTimeOffset?>("--since") { Description = "Only mails received on or after this date (default: Mail:DefaultLookbackDays)." };
        var max = new Option<int>("--max") { Description = "Maximum number of mails to scan.", DefaultValueFactory = _ => 500 };
        var dryRun = new Option<bool>("--dry-run") { Description = "List candidate mails without downloading anything." };

        var command = new Command("fetch", "Scan the mailbox for invoice mails and store their attachments.") { since, max, dryRun };
        command.SetAction(async (parse, ct) =>
        {
            var result = await services.GetRequiredService<Fetch.Handler>()
                .HandleAsync(new Fetch.Command(parse.GetValue(since), parse.GetValue(max), parse.GetValue(dryRun)), ct);

            foreach (var mail in result.Mails)
            {
                var state = mail.AlreadyStored ? "known" : parse.GetValue(dryRun) ? "found" : "saved";
                Console.WriteLine($"[{state}] {mail.ReceivedAt:yyyy-MM-dd} {mail.Sender} | {mail.Subject}");
                foreach (var file in mail.Files)
                    Console.WriteLine($"         - {file}");
            }
            Console.WriteLine($"Scanned {result.Scanned} mails: {result.Candidates} invoice candidates, {result.Saved} saved, {result.AlreadyStored} already stored.");
            return 0;
        });
        return command;
    }
}
