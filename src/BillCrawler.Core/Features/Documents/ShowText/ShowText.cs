using BillCrawler.Core.Shared.Storage;
using BillCrawler.Core.Shared.Text;

namespace BillCrawler.Core.Features.Documents.ShowText;

/// <summary>Slice: the normalized text of a document, exactly as templates and template learning see it.</summary>
public static class ShowText
{
    public sealed record Query(string DocumentId);

    public sealed class Handler(IDocumentStore store, ITextExtractor extractor) : IHandler
    {
        public async Task<ExtractedDocument> HandleAsync(Query query, CancellationToken ct)
        {
            var doc = await store.GetAsync(query.DocumentId, ct) ?? throw new KeyNotFoundException($"Document '{query.DocumentId}' not found.");
            return await extractor.ExtractAsync(doc, ct);
        }
    }
}
