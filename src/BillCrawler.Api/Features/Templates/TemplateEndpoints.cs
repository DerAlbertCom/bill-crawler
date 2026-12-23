using BillCrawler.Api.Hosting;
using Learn = BillCrawler.Core.Features.Templates.LearnTemplate.LearnTemplate;
using List = BillCrawler.Core.Features.Templates.ListTemplates.ListTemplates;

namespace BillCrawler.Api.Features.Templates;

public sealed class ListTemplatesEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/templates", (List.Handler handler, CancellationToken ct) => handler.HandleAsync(ct))
            .WithName("ListTemplates")
            .WithTags("Templates");
}

public sealed class LearnTemplateEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPost("/templates/learn", (Learn.Command command, Learn.Handler handler, CancellationToken ct) =>
                handler.HandleAsync(command, ct))
            .WithName("LearnTemplate")
            .WithTags("Templates");
}
