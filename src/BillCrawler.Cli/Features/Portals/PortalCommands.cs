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

public sealed class RecordPortalCommand : ICliCommand
{
    public IReadOnlyList<string> Group => ["portals"];

    public Command Create(IServiceProvider services)
    {
        var name = new Argument<string>("name") { Description = "Portal name as shown by `portals list`, or any name together with --url." };
        // System.CommandLine has no built-in Uri parser
        var url = new Option<Uri?>("--url")
        {
            Description = "Start page (default: the portal's invoice page).",
            CustomParser = result =>
            {
                var text = result.Tokens.Single().Value;
                if (Uri.TryCreate(text, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
                    return uri;
                result.AddError($"'{text}' is not an absolute http(s) URL.");
                return null;
            },
        };
        var command = new Command("record",
            "Open a visible browser and record all requests to a HAR file until the window is closed. "
            + "Log in and open the invoices; the login is kept for `portals run`.") { name, url };
        command.SetAction(async (parse, ct) =>
        {
            Console.WriteLine("Log in, open the invoice list and download one invoice. Close the browser window when done.");
            var har = await services.GetRequiredService<PlaywrightPortalRunner>().RecordAsync(parse.GetValue(name)!, parse.GetValue(url), ct);
            Console.WriteLine($"Recorded to {har}");
            Console.WriteLine("It contains session cookies and personal data: keep it local.");
            return 0;
        });
        return command;
    }
}
