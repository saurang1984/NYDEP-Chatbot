using Azure.Monitor.OpenTelemetry.AspNetCore;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Http.Resilience;
using NYCDEPChatbot.Web.Components;
using NYCDEPChatbot.Web.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents(o => o.DetailedErrors = builder.Environment.IsDevelopment());

builder.Services.Configure<ChatApiOptions>(builder.Configuration.GetSection(ChatApiOptions.SectionName));
var apiBase = builder.Configuration.GetSection(ChatApiOptions.SectionName).Get<ChatApiOptions>()?.BaseUrl ?? "https://localhost:7106";

builder.Services.AddHttpClient<ChatApiClient>(client =>
    {
        client.BaseAddress = new Uri(apiBase.TrimEnd('/') + "/");
        client.Timeout = Timeout.InfiniteTimeSpan;
    })
    .AddStandardResilienceHandler(o =>
    {
        // Chat POSTs are not idempotent (they append to conversation history), so they are never retried.
        o.Retry.DisableForUnsafeHttpMethods();
        o.AttemptTimeout.Timeout = TimeSpan.FromSeconds(60);
        o.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(90);
        o.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(130);
    });

builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.ForwardLimit = 1;
    o.KnownIPNetworks.Clear();
    o.KnownProxies.Clear();
});

if (!string.IsNullOrWhiteSpace(builder.Configuration["APPLICATIONINSIGHTS_CONNECTION_STRING"]))
{
    // Keyless telemetry ingestion with the app's managed identity (user-assigned when AZURE_CLIENT_ID is set).
    var clientId = builder.Configuration["AZURE_CLIENT_ID"];
    builder.Services.AddOpenTelemetry().UseAzureMonitor(o => o.Credential = new Azure.Identity.ManagedIdentityCredential(
        string.IsNullOrWhiteSpace(clientId) ? Azure.Identity.ManagedIdentityId.SystemAssigned : Azure.Identity.ManagedIdentityId.FromUserAssignedClientId(clientId)));
}

var app = builder.Build();

// Optional: turn this deployment into a permanent redirect (used to forward a retired hostname to the new site).
var redirectTo = app.Configuration["Hosting:RedirectToUrl"];
if (Uri.TryCreate(redirectTo, UriKind.Absolute, out var redirectBase))
{
    app.Run(context =>
    {
        if (context.Request.Path.Equals("/healthz", StringComparison.OrdinalIgnoreCase))
        {
            return context.Response.WriteAsync("Healthy");
        }

        var target = new Uri(redirectBase, context.Request.Path + context.Request.QueryString);
        context.Response.Redirect(target.AbsoluteUri, permanent: true);
        return Task.CompletedTask;
    });
    app.Run();
    return;
}

app.UseForwardedHeaders();
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();
app.Use(async (context, next) =>
{
    var headers = context.Response.Headers;
    headers.XContentTypeOptions = "nosniff";
    headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
    headers.XFrameOptions = "DENY";
    headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
    await next();
});

app.UseAntiforgery();

app.MapStaticAssets();
app.MapGet("/healthz", () => Results.Ok(new { status = "Healthy" }));
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();

