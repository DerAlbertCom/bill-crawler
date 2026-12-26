using BillCrawler.Infrastructure.Portals;

namespace BillCrawler.Cli.Features.Portals;

/// <summary>Asks for a portal's one-time code on the console.</summary>
public sealed class ConsoleSecondFactorPrompt : ISecondFactorPrompt
{
    public async Task<string> AskForCodeAsync(string portal, string message, CancellationToken ct)
    {
        if (Console.IsInputRedirected)
            throw new SecondFactorRequiredException(portal);
        Console.WriteLine($"{portal}: {message}");
        Console.Write("Code: ");
        return (await Task.Run(Console.ReadLine, ct))?.Trim() ?? throw new OperationCanceledException();
    }

    public Task ShowAsync(string portal, string? message, CancellationToken ct)
    {
        if (message is not null)
            Console.WriteLine($"{portal}: {message}");
        return Task.CompletedTask;
    }
}
