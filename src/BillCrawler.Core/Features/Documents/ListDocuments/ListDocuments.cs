using BillCrawler.Core.Shared.Storage;

namespace BillCrawler.Core.Features.Documents.ListDocuments;

/// <summary>Slice: list stored documents with their processing state.</summary>
public static class ListDocuments
{
    public sealed record Query(ProcessingStatus? Status = null);

    public sealed record Item(
        string Id,
        string FileName,
        DocumentKind Kind,
        string SourceType,
        string? Sender,
        string? Subject,
        DateTimeOffset? ReceivedAt,
        ProcessingStatus Status,
        string? TemplateId,
        InvoiceData? Invoice);

    public sealed class Handler(IDocumentStore store) : IHandler
    {
        public async Task<IReadOnlyList<Item>> HandleAsync(Query query, CancellationToken ct)
        {
            var items = new List<Item>();
            await foreach (var doc in store.ListAsync(ct))
            {
                var result = await store.GetResultAsync(doc, ct);
                var status = result?.Status ?? ProcessingStatus.New;
                if (query.Status is { } wanted && wanted != status)
                    continue;
                items.Add(new Item(doc.Id, doc.FileName, doc.Kind, doc.Source.SourceType, doc.Source.Sender, doc.Source.Subject,
                    doc.Source.ReceivedAt, status, result?.TemplateId, result?.Invoice));
            }
            return items.OrderByDescending(i => i.ReceivedAt).ToList();
        }
    }
}
