using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Options;
using Microsoft.Identity.Web;

namespace NYCDEPChatbot.Api.Infrastructure;

public static class AuthenticationExtensions
{
    public const string AdminPolicy = "IngestionAdmin";
    public const string DefaultAdminRole = "Ingestion.Admin";
    internal const string DisabledScheme = "AdminAuthDisabled";

    /// <summary>
    /// Administrative endpoints require a Microsoft Entra ID access token for this API carrying the admin app role.
    /// If Entra is not configured, a deny-all scheme is used so admin endpoints are never exposed.
    /// </summary>
    public static IServiceCollection AddAdminAuthentication(this IServiceCollection services, IConfiguration configuration)
    {
        var azureAd = configuration.GetSection("AzureAd");
        var role = azureAd["AdminRole"] ?? DefaultAdminRole;

        if (!string.IsNullOrWhiteSpace(azureAd["ClientId"]) && !string.IsNullOrWhiteSpace(azureAd["TenantId"]))
        {
            services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
                .AddMicrosoftIdentityWebApi(azureAd);
        }
        else
        {
            services.AddAuthentication(DisabledScheme)
                .AddScheme<AuthenticationSchemeOptions, DenyAllAuthenticationHandler>(DisabledScheme, null);
        }

        services.AddAuthorizationBuilder()
            .AddPolicy(AdminPolicy, p => p.RequireAuthenticatedUser().RequireRole(role));

        return services;
    }
}

/// <summary>Never authenticates anyone; challenges with 401.</summary>
internal sealed class DenyAllAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(AuthenticateResult.NoResult());
}

internal static class ClaimsPrincipalExtensions
{
    public static string DisplayName(this ClaimsPrincipal user) =>
        user.FindFirst("preferred_username")?.Value ?? user.FindFirst(ClaimTypes.Upn)?.Value ?? user.Identity?.Name ?? "unknown";
}
