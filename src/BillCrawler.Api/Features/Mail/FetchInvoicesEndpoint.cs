using BillCrawler.Api.Hosting;
using Fetch = BillCrawler.Core.Features.Mail.FetchInvoices.FetchInvoices;

namespace BillCrawler.Api.Features.Mail;

/// <summary>
/// Sign-in stays a CLI step (`bill-crawler mail login`); the API only fetches, as a background job the browser polls,
/// so a long fetch does not hang on one HTTP request.
/// </summary>
public sealed class FetchInvoicesEndpoint : IEndpoint
{
    /// <param name="CollectRuleId">Only the mails from this collect rule's sender or domain (e.g. its older mails, with <paramref name="Since"/>).</param>
    public sealed record StartRequest(DateTimeOffset? Since = null, string? CollectRuleId = null);

    public void Map(IEndpointRouteBuilder app)
    {
        // Without "since": new mail since the last fetch. With "since": also older mail from that date on.
        // 409 while a fetch of the same mailbox runs (here or in the CLI).
        app.MapPost("/mail/fetch/job", (StartRequest? request, MailFetchJob job) => job.Start(request?.Since, request?.CollectRuleId))
            .WithName("StartMailFetch")
            .WithTags("Mail");

        app.MapGet("/mail/fetch/job", (MailFetchJob job) => job.Status is { } status ? Results.Ok(status) : Results.NoContent())
            .WithName("GetMailFetchJob")
            .WithTags("Mail");

        app.MapPost("/mail/fetch/job/cancel", (MailFetchJob job) => job.Cancel() is { } status ? Results.Ok(status) : Results.NoContent())
            .WithName("CancelMailFetch")
            .WithTags("Mail");

        app.MapGet("/mail/fetch/state", async (Fetch.StateHandler handler, CancellationToken ct) =>
                await handler.HandleAsync(ct) is { } state ? Results.Ok(state) : Results.NoContent())
            .WithName("GetMailFetchState")
            .WithTags("Mail");
    }
}
