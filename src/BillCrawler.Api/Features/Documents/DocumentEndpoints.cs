using BillCrawler.Api.Hosting;
using BillCrawler.Core.Shared.Storage;
using Microsoft.Net.Http.Headers;
using Import = BillCrawler.Core.Features.Documents.ImportDocument.ImportDocument;
using List = BillCrawler.Core.Features.Documents.ListDocuments.ListDocuments;
using Invoice = BillCrawler.Core.Features.Documents.MarkInvoice.MarkInvoice;
using NotInvoice = BillCrawler.Core.Features.Documents.MarkNotInvoice.MarkNotInvoice;
using Process = BillCrawler.Core.Features.Documents.ProcessDocuments.ProcessDocuments;
using Search = BillCrawler.Core.Features.Documents.SearchDocuments.SearchDocuments;

namespace BillCrawler.Api.Features.Documents;

public sealed class ListDocumentsEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/documents", (ProcessingStatus? status, List.Handler handler, CancellationToken ct) =>
                handler.HandleAsync(new List.Query(status), ct))
            .WithName("ListDocuments")
            .WithTags("Documents");

        // One row per mail, newest first, paged on the server. "from"/"before" are instants, so the client decides the time zone.
        app.MapGet("/documents/search", (string? q, ProcessingStatus? status, DateTimeOffset? from, DateTimeOffset? before, string? source,
                    int? page, int? pageSize, Search.Handler handler, CancellationToken ct) =>
                handler.HandleAsync(new Search.Query(q, status, from, before, source, page ?? 1, pageSize ?? 50), ct))
            .WithName("SearchDocuments")
            .WithTags("Documents");

        app.MapGet("/documents/file/{**id}", async (string id, bool? download, IDocumentStore store, HttpContext http, CancellationToken ct) =>
            {
                if (await store.GetAsync(id, ct) is not { } doc) return Results.NotFound();

                // Inline by default so the browser can show the file in the viewer dialog; ?download=true saves it.
                var contentType = string.IsNullOrEmpty(doc.ContentType) || doc.ContentType == "application/octet-stream"
                    ? Import.ContentTypeFor(doc.FileName)
                    : doc.ContentType;
                // Mail bodies are always stored as UTF-8 (older ones without saying so).
                if (doc.Kind == DocumentKind.MailBody && !contentType.Contains("charset", StringComparison.OrdinalIgnoreCase))
                    contentType += "; charset=utf-8";
                var disposition = new ContentDispositionHeaderValue(download == true ? "attachment" : "inline");
                disposition.SetHttpFileName(doc.FileName);
                http.Response.Headers.ContentDisposition = disposition.ToString();
                http.Response.Headers.XContentTypeOptions = "nosniff";
                // Mail bodies and imported HTML are untrusted: never let them run scripts on our origin.
                if (contentType.StartsWith("text/html", StringComparison.OrdinalIgnoreCase))
                    http.Response.Headers.ContentSecurityPolicy = "sandbox";

                return Results.File(doc.FilePath, contentType, enableRangeProcessing: true);
            })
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

public sealed class MarkNotInvoiceEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPost("/documents/not-invoice", (NotInvoice.Command command, NotInvoice.Handler handler, CancellationToken ct) =>
                handler.HandleAsync(command, ct))
            .WithName("MarkNotInvoice")
            .WithTags("Documents");
}

public sealed class MarkInvoiceEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPost("/documents/invoice", (Invoice.Command command, Invoice.Handler handler, CancellationToken ct) =>
                handler.HandleAsync(command, ct))
            .WithName("MarkInvoice")
            .WithTags("Documents");
}
