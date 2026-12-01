using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NYCDEPChatbot.Core.Abstractions;
using NYCDEPChatbot.Tests.TestDoubles;

namespace NYCDEPChatbot.IntegrationTests;

/// <summary>
/// Hosts the real API pipeline (validation, guardrails, auth, rate limiting, serialization) in memory,
/// replacing only the external Azure dependencies (model, search, agent, crawler) with deterministic fakes.
/// </summary>
public class ApiFactory : WebApplicationFactory<Program>
{
    public FakeQueryAnalyzer Analyzer { get; } = new();
    public FakeRetriever Retriever { get; } = new();
    public FakeAnswerGenerator Generator { get; } = new();
    public FakeIndexWriter IndexWriter { get; } = new();
    public FakeCrawler Crawler { get; } = new();
    public FakeAiHealthProbe AiHealth { get; } = new();
    public Dictionary<string, string?> Settings { get; } = new();

    public ApiFactory()
    {
        Retriever.Passages =
        [
            FakeRetriever.Passage("c1", "How to Pay", "https://www.nyc.gov/site/dep/pay-my-bills/how-to-pay.page", "Pay your water bill online, by phone, by mail, or in person."),
        ];
        IndexWriter.CountOverride = 42;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("Foundry:ProjectEndpoint", "https://test.services.ai.azure.com/api/projects/test");
        builder.UseSetting("Foundry:OpenAIEndpoint", "https://test.openai.azure.com/openai/v1/");
        builder.UseSetting("Foundry:ProvisionAgentOnStartup", "false");
        builder.UseSetting("Search:Endpoint", "https://test.search.windows.net");
        builder.UseSetting("Ingestion:ScheduleEnabled", "false");
        builder.UseSetting("Ingestion:RunOnStartupWhenIndexEmpty", "false");
        builder.UseSetting("Crawler:RequestDelayMilliseconds", "0");
        foreach (var (key, value) in Settings)
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureLogging(l => l.SetMinimumLevel(LogLevel.Warning));

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IQueryAnalyzer>();
            services.AddSingleton<IQueryAnalyzer>(Analyzer);
            services.RemoveAll<IKnowledgeRetriever>();
            services.AddSingleton<IKnowledgeRetriever>(Retriever);
            services.RemoveAll<IAnswerGenerator>();
            services.AddSingleton<IAnswerGenerator>(Generator);
            services.RemoveAll<ISearchIndexWriter>();
            services.AddSingleton<ISearchIndexWriter>(IndexWriter);
            services.RemoveAll<ISearchIndexManager>();
            services.AddSingleton<ISearchIndexManager, FakeIndexManager>();
            services.RemoveAll<IAgentProvisioner>();
            services.AddSingleton<IAgentProvisioner, FakeAgentProvisioner>();
            services.RemoveAll<IAiServiceHealthProbe>();
            services.AddSingleton<IAiServiceHealthProbe>(AiHealth);
            services.RemoveAll<IEmbeddingGenerator>();
            services.AddSingleton<IEmbeddingGenerator, FakeEmbeddingGenerator>();
            services.RemoveAll<IWebsiteCrawler>();
            services.AddSingleton<IWebsiteCrawler>(Crawler);

            services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, null);
            services.PostConfigure<AuthenticationOptions>(o =>
            {
                o.DefaultScheme = TestAuthHandler.SchemeName;
                o.DefaultAuthenticateScheme = TestAuthHandler.SchemeName;
                o.DefaultChallengeScheme = TestAuthHandler.SchemeName;
            });
        });
    }
}

public sealed class RateLimitedApiFactory : ApiFactory
{
    public RateLimitedApiFactory() => Settings["RateLimiting:PerClientPerMinute"] = "3";
}

/// <summary>
/// Simulates Entra ID: "X-Test-User" authenticates the caller; "X-Test-Roles" (comma separated) supplies app roles.
/// No header → anonymous (401 on protected endpoints).
/// </summary>
public sealed class TestAuthHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "Test";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue("X-Test-User", out var user))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var claims = new List<Claim> { new(ClaimTypes.Name, user.ToString()) };
        claims.AddRange(Request.Headers["X-Test-Roles"].ToString()
            .Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(r => new Claim(ClaimTypes.Role, r.Trim())));

        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, SchemeName)));
    }
}

