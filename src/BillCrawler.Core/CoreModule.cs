using BillCrawler.Core.Features.Mail;
using BillCrawler.Core.Shared.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BillCrawler.Core;

/// <summary>Marks a slice handler so <see cref="CoreModule"/> registers it automatically.</summary>
public interface IHandler;

public static class CoreModule
{
    /// <summary>Registers every slice handler and the core options. The ports (stores, mailbox, AI, text extraction) come from Infrastructure.</summary>
    public static IServiceCollection AddBillCrawlerCore(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<StorageOptions>(configuration.GetSection(StorageOptions.SectionName));
        services.Configure<MailFetchOptions>(configuration.GetSection(MailFetchOptions.SectionName));
        services.TryAddSingleton(TimeProvider.System);

        var handlers = typeof(CoreModule).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IHandler).IsAssignableFrom(t));
        foreach (var handler in handlers)
            services.AddTransient(handler);

        return services;
    }
}
