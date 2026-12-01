using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using NYCDEPChatbot.Core.Abstractions;
using NYCDEPChatbot.Core.Options;
using NYCDEPChatbot.Ingestion.Crawling;
using NYCDEPChatbot.Ingestion.Extraction;
using NYCDEPChatbot.Ingestion.Pipeline;

namespace NYCDEPChatbot.Ingestion;

public static class IngestionServiceCollectionExtensions
{
    /// <param name="enableScheduler">When true, registers the background scheduled refresh.</param>
    public static IServiceCollection AddChatbotIngestion(this IServiceCollection services, IConfiguration configuration, bool enableScheduler = true)
    {
        services.AddOptions<CrawlerOptions>().Bind(configuration.GetSection(CrawlerOptions.SectionName));
        services.AddOptions<IngestionOptions>().Bind(configuration.GetSection(IngestionOptions.SectionName));
        services.AddSingleton(TimeProvider.System);

        var crawler = configuration.GetSection(CrawlerOptions.SectionName).Get<CrawlerOptions>() ?? new CrawlerOptions();
        var attemptTimeout = TimeSpan.FromSeconds(Math.Max(5, crawler.RequestTimeoutSeconds));

        services.AddHttpClient<IWebsiteCrawler, WebsiteCrawler>(client =>
            {
                client.DefaultRequestHeaders.UserAgent.ParseAdd(crawler.UserAgent);
                client.DefaultRequestHeaders.Accept.ParseAdd("text/html,application/xhtml+xml,application/pdf;q=0.9,*/*;q=0.5");
                client.Timeout = Timeout.InfiniteTimeSpan; // governed by the resilience pipeline
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = true,
                MaxAutomaticRedirections = 5,
                AutomaticDecompression = System.Net.DecompressionMethods.All,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            })
            .AddStandardResilienceHandler(o =>
            {
                // Retries honour Retry-After on 429/503 and back off exponentially with jitter.
                o.Retry.MaxRetryAttempts = Math.Max(0, crawler.MaxRetries);
                o.Retry.BackoffType = Polly.DelayBackoffType.Exponential;
                o.Retry.UseJitter = true;
                o.Retry.Delay = TimeSpan.FromSeconds(2);
                o.AttemptTimeout.Timeout = attemptTimeout;
                o.TotalRequestTimeout.Timeout = attemptTimeout * (crawler.MaxRetries + 2) + TimeSpan.FromSeconds(30);
                o.CircuitBreaker.SamplingDuration = attemptTimeout * 2 + TimeSpan.FromSeconds(1);
                o.CircuitBreaker.MinimumThroughput = 20;
                o.CircuitBreaker.FailureRatio = 0.5;
            });

        services.AddSingleton<IContentExtractor, HtmlContentExtractor>();
        services.AddSingleton<IContentExtractor, PdfContentExtractor>();
        services.AddScoped<IIngestionPipeline, IngestionPipeline>();
        services.AddSingleton<IIngestionCoordinator, IngestionCoordinator>();

        if (enableScheduler)
        {
            services.AddHostedService<ScheduledIngestionService>();
        }

        return services;
    }
}
