using System.CommandLine;
using BillCrawler.Cli.Hosting;
using BillCrawler.Core;
using BillCrawler.Core.Features.Mail;
using BillCrawler.Core.Shared.Ai;
using BillCrawler.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    // Command-line args belong to System.CommandLine, not to configuration.
    Args = [],
    ContentRootPath = AppContext.BaseDirectory,
});

builder.Configuration
    .AddJsonFile("appsettings.json", optional: true)
    .AddJsonFile("appsettings.Local.json", optional: true)
    .AddUserSecrets<Program>(optional: true)
    .AddEnvironmentVariables("BILLCRAWLER_");

builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole(o => o.SingleLine = true);
builder.Logging.SetMinimumLevel(args.Contains("--verbose") ? LogLevel.Information : LogLevel.Warning);

builder.Services
    .AddBillCrawlerCore(builder.Configuration)
    .AddBillCrawlerInfrastructure(builder.Configuration)
    .AddCliCommands();
builder.Services.AddSingleton<BillCrawler.Infrastructure.Portals.ISecondFactorPrompt, BillCrawler.Cli.Features.Portals.ConsoleSecondFactorPrompt>();

using var host = builder.Build();

var root = CliCommands.BuildRoot(host.Services, "bill-crawler: collects invoices from mailboxes and web portals and parses them.");
root.Options.Add(new Option<bool>("--verbose") { Description = "Show log output.", Recursive = true });

try
{
    return await root.Parse(args).InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false });
}
catch (Exception ex) when (ex is MailNotSignedInException or AiException or KeyNotFoundException or InvalidOperationException or ArgumentException)
{
    Console.Error.WriteLine($"Error: {ex.Message}");
    return 1;
}
catch (OperationCanceledException)
{
    return 130;
}
