using System.CommandLine;
using Microsoft.Extensions.DependencyInjection;

namespace BillCrawler.Cli.Hosting;

/// <summary>A CLI command for one Core slice. Found by assembly scan.</summary>
public interface ICliCommand
{
    /// <summary>Parent command groups, e.g. <c>["mail"]</c> for <c>bill-crawler mail fetch</c>.</summary>
    IReadOnlyList<string> Group { get; }

    Command Create(IServiceProvider services);
}

public static class CliCommands
{
    public static IServiceCollection AddCliCommands(this IServiceCollection services)
    {
        var commands = typeof(CliCommands).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(ICliCommand).IsAssignableFrom(t));
        foreach (var command in commands)
            services.AddSingleton(typeof(ICliCommand), command);
        return services;
    }

    /// <summary>Builds the command tree; groups are created on demand from <see cref="ICliCommand.Group"/>.</summary>
    public static RootCommand BuildRoot(IServiceProvider services, string description)
    {
        var root = new RootCommand(description);
        foreach (var slice in services.GetServices<ICliCommand>())
        {
            Command parent = root;
            foreach (var name in slice.Group)
            {
                var group = parent.Subcommands.FirstOrDefault(c => c.Name == name);
                if (group is null)
                {
                    group = new Command(name, GroupDescription(name));
                    parent.Subcommands.Add(group);
                }
                parent = group;
            }
            parent.Subcommands.Add(slice.Create(services));
        }
        return root;
    }

    private static string GroupDescription(string name) => name switch
    {
        "mail" => "Office 365 mailbox: sign in and fetch invoice mails.",
        "documents" => "Stored documents: list, import, process, mark as (not) an invoice.",
        "rules" => "Not-an-invoice rules: list, edit, delete. Collect rules under `rules collect`.",
        "collect" => "Collect rules: collect mails the invoice keywords miss (add, list, edit, delete).",
        "templates" => "Parsing templates: learn with AI, list.",
        "portals" => "Web portals crawled with Playwright.",
        _ => $"{name} commands",
    };
}
