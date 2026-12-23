using System.Text.Json.Serialization;
using BillCrawler.Api.Hosting;
using BillCrawler.Core;
using BillCrawler.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

builder.Configuration
    .AddJsonFile("appsettings.Local.json", optional: true)
    .AddUserSecrets<Program>(optional: true)
    .AddEnvironmentVariables("BILLCRAWLER_");

builder.Services
    .AddBillCrawlerCore(builder.Configuration)
    .AddBillCrawlerInfrastructure(builder.Configuration)
    .AddEndpoints();
builder.Services.AddSingleton<BillCrawler.Api.Features.Mail.MailFetchJob>();
builder.Services.AddSingleton<BillCrawler.Api.Features.Portals.PortalJobs>();
builder.Services.AddSingleton<BillCrawler.Infrastructure.Portals.ISecondFactorPrompt>(sp => sp.GetRequiredService<BillCrawler.Api.Features.Portals.PortalJobs>());

builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<KnownExceptionHandler>();
builder.Services.AddOpenApi();

var app = builder.Build();

app.UseExceptionHandler();
if (app.Environment.IsDevelopment())
    app.MapOpenApi();

app.MapEndpoints();

app.Run();
