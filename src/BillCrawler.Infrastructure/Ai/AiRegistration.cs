using BillCrawler.Core.Shared.Ai;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace BillCrawler.Infrastructure.Ai;

public static class AiRegistration
{
    internal static IServiceCollection AddAiProviders(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<AiOptions>(configuration.GetSection(AiOptions.SectionName));
        // Created on first use, so commands that never call an AI don't need its credentials.
        services.AddSingleton<IAiClient>(sp => sp.GetRequiredService<IOptions<AiOptions>>().Value.Provider switch
        {
            AiProvider.OpenAICompatible => ActivatorUtilities.CreateInstance<OpenAiCompatibleAiClient>(sp),
            _ => ActivatorUtilities.CreateInstance<AnthropicAiClient>(sp),
        });
        return services;
    }
}
