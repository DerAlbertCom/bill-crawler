namespace BillCrawler.Api.Hosting;

/// <summary>HTTP endpoints for one Core slice. Found by assembly scan.</summary>
public interface IEndpoint
{
    void Map(IEndpointRouteBuilder app);
}

public static class Endpoints
{
    public static IServiceCollection AddEndpoints(this IServiceCollection services)
    {
        var endpoints = typeof(Endpoints).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IEndpoint).IsAssignableFrom(t));
        foreach (var endpoint in endpoints)
            services.AddSingleton(typeof(IEndpoint), endpoint);
        return services;
    }

    public static IEndpointRouteBuilder MapEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api");
        foreach (var endpoint in app.ServiceProvider.GetServices<IEndpoint>())
            endpoint.Map(api);
        return app;
    }
}
