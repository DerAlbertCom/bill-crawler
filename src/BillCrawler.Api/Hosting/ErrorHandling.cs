using BillCrawler.Api.Features.Portals;
using BillCrawler.Core.Features.Mail;
using BillCrawler.Core.Shared.Ai;
using Microsoft.AspNetCore.Diagnostics;

namespace BillCrawler.Api.Hosting;

/// <summary>Turns known Core exceptions into problem responses, so endpoints stay free of try/catch.</summary>
public sealed class KnownExceptionHandler(IProblemDetailsService problems) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken ct)
    {
        var status = exception switch
        {
            KeyNotFoundException => StatusCodes.Status404NotFound,
            MailNotSignedInException or MailFetchRunningException or PortalJobRunningException => StatusCodes.Status409Conflict,
            InvalidOperationException or ArgumentException => StatusCodes.Status400BadRequest,
            AiException => StatusCodes.Status502BadGateway,
            _ => 0,
        };
        if (status == 0)
            return false;

        context.Response.StatusCode = status;
        return await problems.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            Exception = exception,
            ProblemDetails = { Status = status, Title = exception.Message },
        });
    }
}
