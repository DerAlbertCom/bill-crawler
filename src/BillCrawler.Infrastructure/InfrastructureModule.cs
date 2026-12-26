using BillCrawler.Core.Features.Mail;
using BillCrawler.Core.Shared.Classification;
using BillCrawler.Core.Shared.Pdf;
using BillCrawler.Core.Shared.Storage;
using BillCrawler.Core.Shared.Templates;
using BillCrawler.Core.Shared.Text;
using BillCrawler.Infrastructure.Ai;
using BillCrawler.Infrastructure.Mail;
using BillCrawler.Infrastructure.Pdf;
using BillCrawler.Infrastructure.Portals;
using BillCrawler.Infrastructure.Portals.BipAndGo;
using BillCrawler.Infrastructure.Portals.Congstar;
using BillCrawler.Infrastructure.Portals.EasyPark;
using BillCrawler.Infrastructure.Portals.EweGo;
using BillCrawler.Infrastructure.Portals.Ghost;
using BillCrawler.Infrastructure.Portals.Ksta;
using BillCrawler.Infrastructure.Portals.Leo;
using BillCrawler.Infrastructure.Portals.Microsoft365;
using BillCrawler.Infrastructure.Portals.Paddle;
using BillCrawler.Infrastructure.Portals.Spiegel;
using BillCrawler.Infrastructure.Portals.Tesla;
using BillCrawler.Infrastructure.Portals.YouTube;
using BillCrawler.Infrastructure.Storage;
using BillCrawler.Infrastructure.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BillCrawler.Infrastructure;

public static class InfrastructureModule
{
    /// <summary>Implements the Core ports with external systems and libraries.</summary>
    public static IServiceCollection AddBillCrawlerInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<IDocumentStore, FileSystemDocumentStore>();
        services.AddSingleton<ITemplateStore, FileSystemTemplateStore>();
        services.AddSingleton<INotInvoiceRuleStore, FileSystemNotInvoiceRuleStore>();
        services.AddSingleton<ICollectRuleStore, FileSystemCollectRuleStore>();
        services.AddSingleton<IMailFetchStateStore, FileSystemMailFetchStateStore>();
        services.AddSingleton<IMailFetchLock, FileSystemMailFetchLock>();
        services.AddSingleton<ITextExtractor, PdfHtmlTextExtractor>();
        services.AddSingleton<IHtmlPdfPrinter, PlaywrightHtmlPdfPrinter>();

        services.Configure<GraphMailOptions>(configuration.GetSection(GraphMailOptions.SectionName));
        services.AddSingleton<GraphMailboxClient>();
        services.AddSingleton<IMailboxClient>(sp => sp.GetRequiredService<GraphMailboxClient>());
        services.AddSingleton<IMailboxLogin>(sp => sp.GetRequiredService<GraphMailboxClient>());

        services.AddAiProviders(configuration);

        services.AddSingleton<MailedCodeReader>();
        // One IPortalCrawler per vendor portal.
        services.AddSingleton<IPortalCrawler, BipAndGoCrawler>();
        services.AddSingleton<IPortalCrawler, CongstarCrawler>();
        services.AddSingleton<IPortalCrawler, PaddleCrawler>();
        services.AddSingleton<IPortalCrawler, EasyParkCrawler>();
        services.AddSingleton<IPortalCrawler, EweGoCrawler>();
        services.AddSingleton<IPortalCrawler, GhostCrawler>();
        services.AddSingleton<IPortalCrawler, TeslaCrawler>();
        services.AddSingleton<IPortalCrawler, YouTubeCrawler>();
        services.AddSingleton<IPortalCrawler, SpiegelCrawler>();
        services.AddSingleton<IPortalCrawler, KstaCrawler>();
        services.AddSingleton<IPortalCrawler, LeoCrawler>();
        services.AddSingleton<IPortalCrawler, Microsoft365Crawler>();
        // Hosts with a person at hand (CLI, web UI) register their own prompt.
        services.TryAddSingleton<ISecondFactorPrompt, UnavailableSecondFactorPrompt>();
        services.AddSingleton<PlaywrightPortalRunner>();

        return services;
    }
}
