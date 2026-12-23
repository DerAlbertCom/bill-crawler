using System.CommandLine;
using BillCrawler.Cli.Hosting;
using BillCrawler.Core.Features.Mail;
using BillCrawler.Core.Shared.Storage;
using BillCrawler.Infrastructure.Portals;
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
        var since = new Option<DateTimeOffset?>("--since") { Description = "Also collect older mail: scan from this date on. Default: new mail since the last fetch (the first time Mail:DefaultLookbackDays back)." };
        var max = new Option<int>("--max") { Description = "Maximum number of mails to scan.", DefaultValueFactory = _ => 500 };
        var dryRun = new Option<bool>("--dry-run") { Description = "List candidate mails without downloading anything." };
        var rule = new Option<string?>("--rule") { Description = "Only scan the mails from the sender or domain of this collect rule (`rules collect list`), e.g. with --since to collect its older mails. Does not move the new-mail mark." };

        var command = new Command("fetch", "Scan the mailbox for invoice mails and store their attachments.") { since, max, dryRun, rule };
        command.SetAction(async (parse, ct) =>
        {
            // One fetch per mailbox at a time, also against a fetch running in the web UI.
            using var held = services.GetRequiredService<IMailFetchLock>().TryAcquire() ?? throw new MailFetchRunningException();
            var result = await services.GetRequiredService<Fetch.Handler>()
                .HandleAsync(new Fetch.Command(parse.GetValue(since), parse.GetValue(max), parse.GetValue(dryRun), parse.GetValue(rule)), ct);

            foreach (var mail in result.Mails)
            {
                var state = mail.AlreadyStored ? "known" : parse.GetValue(dryRun) ? "found" : "saved";
                Console.WriteLine($"[{state}] {mail.ReceivedAt:yyyy-MM-dd} {mail.Sender} | {mail.Subject}");
                foreach (var file in mail.Files)
                    Console.WriteLine($"         - {file}");
            }
            Console.WriteLine($"Scanned {result.Scanned} mails from {result.Since:yyyy-MM-dd HH:mm}: {result.Candidates} invoice candidates, {result.Saved} saved, {result.AlreadyStored} already stored.");
            if (result.SkippedInFolders > 0)
                Console.WriteLine($"Skipped {result.SkippedInFolders} mails in Mail:SkipFolders (by default Deleted Items and Junk).");
            if (result.Mails.Select(m => m.Stored).OfType<SourceInfo>().ToList() is { Count: > 0 } stored
                && await services.GetRequiredService<PlaywrightPortalRunner>().RunForMailsAsync(stored, ct) is > 0 and var fromPortals)
                Console.WriteLine($"{fromPortals} invoice(s) downloaded from links in the new mails (portals without login).");
            if (result.More)
                Console.WriteLine(parse.GetValue(since) is null && parse.GetValue(rule) is null
                    ? "More mail to scan: run `mail fetch` again to continue."
                    : $"More mail to scan: continue with `mail fetch --since {result.ScannedThrough:O}{(parse.GetValue(rule) is { } r ? $" --rule {r}" : "")}`.");
            return 0;
        });
        return command;
    }
}
