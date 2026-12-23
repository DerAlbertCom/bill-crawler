using BillCrawler.Api.Hosting;
using BillCrawler.Core.Shared.Storage;
using Import = BillCrawler.Core.Features.Documents.ImportDocument.ImportDocument;
using List = BillCrawler.Core.Features.Documents.ListDocuments.ListDocuments;
using Process = BillCrawler.Core.Features.Documents.ProcessDocuments.ProcessDocuments;

namespace BillCrawler.Api.Features.Documents;

public sealed class ListDocumentsEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/documents", (ProcessingStatus? status, List.Handler handler, CancellationToken ct) =>
                handler.HandleAsync(new List.Query(status), ct))
            .WithName("ListDocuments")
            .WithTags("Documents");

        app.MapGet("/documents/file/{**id}", async (string id, IDocumentStore store, CancellationToken ct) =>
                await store.GetAsync(id, ct) is { } doc
                    ? Results.File(doc.FilePath, doc.ContentType, doc.FileName, enableRangeProcessing: true)
                    : Results.NotFound())
            .WithName("GetDocumentFile")
            .WithTags("Documents");
    }
}

public sealed class ImportDocumentEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPost("/documents/import", async (IFormFile file, string? sender, Import.Handler handler, CancellationToken ct) =>
            {
                using var ms = new MemoryStream();
                await file.CopyToAsync(ms, ct);
                var contentType = string.IsNullOrEmpty(file.ContentType) ? Import.ContentTypeFor(file.FileName) : file.ContentType;
                var doc = await handler.HandleAsync(new Import.Command(file.FileName, contentType, ms.ToArray(), sender), ct);
                return Results.Ok(new { doc.Id });
            })
            .DisableAntiforgery()
            .WithName("ImportDocument")
            .WithTags("Documents");
}

public sealed class ProcessDocumentsEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPost("/documents/process", (Process.Command? command, Process.Handler handler, CancellationToken ct) =>
                handler.HandleAsync(command ?? new Process.Command(), ct))
            .WithName("ProcessDocuments")
            .WithTags("Documents");
}
