using System.Text.Json.Serialization;
using Azure.Monitor.OpenTelemetry.AspNetCore;
using Azure.Core;
using Microsoft.AspNetCore.HttpOverrides;
using NYCDEPChatbot.Api;
using NYCDEPChatbot.Api.Endpoints;
using NYCDEPChatbot.Api.Infrastructure;
using NYCDEPChatbot.Core;
using NYCDEPChatbot.Infrastructure;
using NYCDEPChatbot.Ingestion;
using OpenTelemetry.Trace;

var builder = WebApplication.CreateBuilder(args);
var command = CliCommands.Parse(args);

builder.Services
    .AddChatbotCore(builder.Configuration)
    .AddChatbotInfrastructure(builder.Configuration)
    .AddChatbotIngestion(builder.Configuration, enableScheduler: command is null);

builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<SafeExceptionHandler>();
builder.Services.AddAdminAuthentication(builder.Configuration);
builder.Services.AddChatRateLimiting(builder.Configuration);
builder.Services.AddHealthChecks()
    .AddCheck<SearchIndexHealthCheck>("search-index")
    .AddCheck<AiServiceHealthCheck>("foundry-agent");

if (command is null)
{
    builder.Services.AddHostedService<StartupInitializer>();
}

builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    // App Service front ends terminate TLS and append the client IP; trust only the last hop.
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.ForwardLimit = 1;
    o.KnownIPNetworks.Clear();
    o.KnownProxies.Clear();
});

if (!string.IsNullOrWhiteSpace(builder.Configuration["APPLICATIONINSIGHTS_CONNECTION_STRING"]))
{
    builder.Services.AddOpenTelemetry()
        .UseAzureMonitor()
        .WithTracing(t => t.AddSource("NYCDEPChatbot.Chat", "NYCDEPChatbot.Ingestion"));

    // Keyless (Entra ID) telemetry ingestion via managed identity.
    builder.Services.AddOptions<AzureMonitorOptions>()
        .Configure<IServiceProvider>((o, sp) => o.Credential = sp.GetRequiredService<TokenCredential>());
}

var app = builder.Build();

if (command is not null)
{
    return await CliCommands.RunAsync(app, command);
}

app.UseForwardedHeaders();
app.UseExceptionHandler();
if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
}

app.UseHttpsRedirection();
app.Use(async (context, next) =>
{
    context.Response.Headers.XContentTypeOptions = "nosniff";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    context.Response.Headers.CacheControl = "no-store";
    await next();
});

app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapChatEndpoints();
app.MapAdminEndpoints();
app.MapHealthEndpoints();

await app.RunAsync();
return 0;

/// <summary>Exposed for WebApplicationFactory-based integration tests.</summary>
public partial class Program;
