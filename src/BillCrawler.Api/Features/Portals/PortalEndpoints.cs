using BillCrawler.Api.Hosting;

namespace BillCrawler.Api.Features.Portals;

/// <summary>
/// Web portals: log in on demand (with a one-time code typed in the UI) and download invoices, as background runs
/// the browser polls.
/// </summary>
public sealed class PortalEndpoints : IEndpoint
{
    public sealed record StartRequest(bool LoginOnly = false, DateTimeOffset? Since = null);

    public sealed record CodeRequest(string Code);

    public void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/portals").WithTags("Portals");

        group.MapGet("", (PortalJobs jobs, CancellationToken ct) => jobs.ListAsync(ct))
            .WithName("ListPortals");

        // 409 while a run of this portal goes on.
        group.MapPost("/{name}/job", (string name, StartRequest? request, PortalJobs jobs) =>
                jobs.Start(name, request?.LoginOnly ?? false, request?.Since))
            .WithName("StartPortalJob");

        group.MapGet("/{name}/job", (string name, PortalJobs jobs) => jobs.Status(name) is { } status ? Results.Ok(status) : Results.NoContent())
            .WithName("GetPortalJob");

        group.MapPost("/{name}/job/code", (string name, CodeRequest request, PortalJobs jobs) => jobs.SubmitCode(name, request.Code))
            .WithName("SubmitPortalCode");

        group.MapPost("/{name}/job/cancel", (string name, PortalJobs jobs) => jobs.Cancel(name) is { } status ? Results.Ok(status) : Results.NoContent())
            .WithName("CancelPortalJob");
    }
}
