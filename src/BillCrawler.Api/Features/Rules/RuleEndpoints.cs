using BillCrawler.Api.Hosting;
using AddCollect = BillCrawler.Core.Features.Rules.AddCollectRule.AddCollectRule;
using DeleteCollect = BillCrawler.Core.Features.Rules.DeleteCollectRule.DeleteCollectRule;
using ListCollect = BillCrawler.Core.Features.Rules.ListCollectRules.ListCollectRules;
using Add = BillCrawler.Core.Features.Rules.AddRule.AddRule;
using Update = BillCrawler.Core.Features.Rules.UpdateRule.UpdateRule;
using UpdateCollect = BillCrawler.Core.Features.Rules.UpdateCollectRule.UpdateCollectRule;
using Delete = BillCrawler.Core.Features.Rules.DeleteRule.DeleteRule;
using List = BillCrawler.Core.Features.Rules.ListRules.ListRules;

namespace BillCrawler.Api.Features.Rules;

public sealed class ListRulesEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/rules", (List.Handler handler, CancellationToken ct) => handler.HandleAsync(ct))
            .WithName("ListRules")
            .WithTags("Rules");
}

public sealed class DeleteRuleEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapDelete("/rules/{id}", (string id, Delete.Handler handler, CancellationToken ct) => handler.HandleAsync(new Delete.Command(id), ct))
            .WithName("DeleteRule")
            .WithTags("Rules");
}

public sealed class ListCollectRulesEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/rules/collect", (ListCollect.Handler handler, CancellationToken ct) => handler.HandleAsync(ct))
            .WithName("ListCollectRules")
            .WithTags("Rules");
}

public sealed class AddCollectRuleEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPost("/rules/collect", (AddCollect.Command command, AddCollect.Handler handler, CancellationToken ct) => handler.HandleAsync(command, ct))
            .WithName("AddCollectRule")
            .WithTags("Rules");
}

public sealed class DeleteCollectRuleEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapDelete("/rules/collect/{id}", async (string id, DeleteCollect.Handler handler, CancellationToken ct) =>
            {
                await handler.HandleAsync(new DeleteCollect.Command(id), ct);
                return Results.NoContent();
            })
            .WithName("DeleteCollectRule")
            .WithTags("Rules");
}

public sealed class UpdateRuleEndpoint : IEndpoint
{
    public sealed record Body(string? Sender, string? SenderDomain, string? SubjectContains);

    // The UI processes afterwards, so the files the rule no longer marks are read again.
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPut("/rules/{id}", (string id, Body body, Update.Handler handler, CancellationToken ct) =>
                handler.HandleAsync(new Update.Command(id, body.Sender, body.SenderDomain, body.SubjectContains), ct))
            .WithName("UpdateRule")
            .WithTags("Rules");
}

public sealed class UpdateCollectRuleEndpoint : IEndpoint
{
    public sealed record Body(string? Sender, string? SenderDomain, string? SubjectContains, BillCrawler.Core.Shared.Storage.DocumentType? DocumentType);

    public void Map(IEndpointRouteBuilder app) =>
        app.MapPut("/rules/collect/{id}", (string id, Body body, UpdateCollect.Handler handler, CancellationToken ct) =>
                handler.HandleAsync(new UpdateCollect.Command(id, body.Sender, body.SenderDomain, body.SubjectContains, body.DocumentType), ct))
            .WithName("UpdateCollectRule")
            .WithTags("Rules");
}

public sealed class AddRuleEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPost("/rules", (Add.Command command, Add.Handler handler, CancellationToken ct) => handler.HandleAsync(command, ct))
            .WithName("AddRule")
            .WithTags("Rules");
}
