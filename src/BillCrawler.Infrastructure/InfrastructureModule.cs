using BillCrawler.Core.Features.Mail;
using BillCrawler.Core.Shared.Classification;
using BillCrawler.Core.Shared.Storage;
using BillCrawler.Core.Shared.Templates;
using BillCrawler.Core.Shared.Text;
using BillCrawler.Infrastructure.Ai;
using BillCrawler.Infrastructure.Mail;
using BillCrawler.Infrastructure.Portals;
using BillCrawler.Infrastructure.Storage;
using BillCrawler.Infrastructure.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace BillCrawler.Infrastructure;

public static class InfrastructureModule
{
    /// <summary>Implements the Core ports with external systems and libraries.</summary>
    public static IServiceCollection AddBillCrawlerInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<IDocumentStore, FileSystemDocumentStore>();
        services.AddSingleton<ITemplateStore, FileSystemTemplateStore>();
        services.AddSingleton<INotInvoiceRuleStore, FileSystemNotInvoiceRuleStore>();
        services.AddSingleton<IMailFetchStateStore, FileSystemMailFetchStateStore>();
        services.AddSingleton<IMailFetchLock, FileSystemMailFetchLock>();
        services.AddSingleton<ITextExtractor, PdfHtmlTextExtractor>();

        services.Configure<GraphMailOptions>(configuration.GetSection(GraphMailOptions.SectionName));
        services.AddSingleton<GraphMailboxClient>();
        services.AddSingleton<IMailboxClient>(sp => sp.GetRequiredService<GraphMailboxClient>());
        services.AddSingleton<IMailboxLogin>(sp => sp.GetRequiredService<GraphMailboxClient>());

        services.AddAiProviders(configuration);

        // Portal crawlers register themselves here as IPortalCrawler once implemented.
        services.AddSingleton<PlaywrightPortalRunner>();

        return services;
    }
}
