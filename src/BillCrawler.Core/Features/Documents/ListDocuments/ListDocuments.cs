using BillCrawler.Core.Shared.Storage;

namespace BillCrawler.Core.Features.Documents.ListDocuments;

/// <summary>Slice: list stored documents with their processing state.</summary>
public static class ListDocuments
{
    public sealed record Query(ProcessingStatus? Status = null);

    /// <param name="GroupId">Same for all files of one source item (e.g. a mail with its attachments and body).</param>
    public sealed record Item(
        string Id,
        string GroupId,
        string FileName,
        DocumentKind Kind,
        string SourceType,
        string? Sender,
        string? Subject,
        DateTimeOffset? ReceivedAt,
        ProcessingStatus Status,
        string? TemplateId,
        InvoiceData? Invoice,
        string? RuleId,
        UserMark? Mark);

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
                items.Add(new Item(doc.Id, GroupIdOf(doc.Source), doc.FileName, doc.Kind, doc.Source.SourceType, doc.Source.Sender, doc.Source.Subject,
                    doc.Source.ReceivedAt, status, result?.TemplateId, result?.Invoice, result?.RuleId, result?.Mark));
            }
            return items.OrderByDescending(i => i.ReceivedAt).ToList();
        }
    }

    public static string GroupIdOf(SourceInfo source) => $"{source.SourceType}:{source.SourceId}";
}
