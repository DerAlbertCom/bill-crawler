using BillCrawler.Api.Hosting;
using Fetch = BillCrawler.Core.Features.Mail.FetchInvoices.FetchInvoices;

namespace BillCrawler.Api.Features.Mail;

/// <summary>Sign-in stays a CLI step (`bill-crawler mail login`); the API only fetches.</summary>
public sealed class FetchInvoicesEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPost("/mail/fetch", (Fetch.Command? command, Fetch.Handler handler, CancellationToken ct) =>
                handler.HandleAsync(command ?? new Fetch.Command(), ct))
            .WithName("FetchMailInvoices")
            .WithTags("Mail");
}
