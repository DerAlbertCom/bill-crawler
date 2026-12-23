using BillCrawler.Core.Shared.Storage;

namespace BillCrawler.Core.Features.Documents.MarkInvoice;

/// <summary>
/// Slice: the user takes back "not an invoice" for a source item, or overrules a rule that matched it. The files go back
/// to <see cref="ProcessingStatus.New"/> and not-an-invoice rules no longer apply to them; run processing afterwards.
/// </summary>
public static class MarkInvoice
{
    /// <param name="DocumentId">Any file of the item; all files of that item are reset.</param>
    public sealed record Command(string DocumentId);

    public sealed record Result(int Reset);

    public sealed class Handler(IDocumentStore store) : IHandler
    {
        public async Task<Result> HandleAsync(Command command, CancellationToken ct)
        {
            var doc = await store.GetAsync(command.DocumentId, ct) ?? throw new KeyNotFoundException($"Document '{command.DocumentId}' not found.");
            var reset = 0;
            var result = new ProcessingResult(ProcessingStatus.New, null, null, ["Marked as an invoice by the user."], DateTimeOffset.UtcNow,
                Mark: UserMark.Invoice);
            await foreach (var file in store.ListAsync(ct))
            {
                if (file.Source != doc.Source)
                    continue;
                await store.SaveResultAsync(file, result, ct);
                reset++;
            }
            return new Result(reset);
        }
    }
}
