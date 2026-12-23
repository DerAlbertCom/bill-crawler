using BillCrawler.Api.Hosting;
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
