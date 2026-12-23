using System.CommandLine;
using BillCrawler.Cli.Hosting;
using BillCrawler.Infrastructure.Portals;
using Microsoft.Extensions.DependencyInjection;

namespace BillCrawler.Cli.Features.Portals;

public sealed class ListPortalsCommand : ICliCommand
{
    public IReadOnlyList<string> Group => ["portals"];

    public Command Create(IServiceProvider services)
    {
        var command = new Command("list", "List the web portals that have a crawler.");
        command.SetAction(_ =>
        {
            var portals = services.GetRequiredService<PlaywrightPortalRunner>().Portals;
            Console.WriteLine(portals.Count == 0 ? "No portal crawlers implemented yet." : string.Join(Environment.NewLine, portals));
            return 0;
        });
        return command;
    }
}

public sealed class RunPortalCommand : ICliCommand
{
    public IReadOnlyList<string> Group => ["portals"];

    public Command Create(IServiceProvider services)
    {
        var name = new Argument<string>("name") { Description = "Portal name as shown by `portals list`." };
        var since = new Option<DateTimeOffset?>("--since") { Description = "Only invoices from this date on (default: 90 days)." };
        var headed = new Option<bool>("--headed") { Description = "Show the browser window, e.g. to debug a crawler." };
        var command = new Command("run", "Log in to a portal and download new invoices.") { name, since, headed };
        command.SetAction(async (parse, ct) =>
        {
            var saved = await services.GetRequiredService<PlaywrightPortalRunner>().RunAsync(
                parse.GetValue(name)!, parse.GetValue(since) ?? DateTimeOffset.UtcNow.AddDays(-90), headless: !parse.GetValue(headed), ct);
            Console.WriteLine($"{saved} new invoice(s) stored.");
            return 0;
        });
        return command;
    }
}
