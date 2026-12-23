using BillCrawler.Core.Shared.Classification;

namespace BillCrawler.Core.Features.Rules.DeleteCollectRule;

/// <summary>Slice: delete a collect rule. Mails it collected stay stored; only future fetches no longer pick such mails.</summary>
public static class DeleteCollectRule
{
    public sealed record Command(string Id);

    public sealed class Handler(ICollectRuleStore rules) : IHandler
    {
        public async Task HandleAsync(Command command, CancellationToken ct)
        {
            if (!await rules.DeleteAsync(command.Id, ct))
                throw new KeyNotFoundException($"Collect rule '{command.Id}' not found.");
        }
    }
}
