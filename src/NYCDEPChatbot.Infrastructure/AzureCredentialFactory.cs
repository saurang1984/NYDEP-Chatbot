using Azure.Core;
using Azure.Identity;
using NYCDEPChatbot.Core.Options;

namespace NYCDEPChatbot.Infrastructure;

public static class AzureCredentialFactory
{
    /// <summary>
    /// Managed identity when running in Azure (App Service sets IDENTITY_ENDPOINT); developer credentials
    /// (Azure CLI, azd, Visual Studio, Azure PowerShell) locally. No keys are used anywhere.
    /// Choosing explicitly avoids the slow IMDS probe that DefaultAzureCredential performs on developer machines.
    /// </summary>
    public static TokenCredential Create(FoundryOptions options)
    {
        if (IsRunningInAzure())
        {
            // User-assigned identity (Container Apps) via config or AZURE_CLIENT_ID; otherwise system-assigned.
            var clientId = !string.IsNullOrWhiteSpace(options.ManagedIdentityClientId)
                ? options.ManagedIdentityClientId
                : Environment.GetEnvironmentVariable("AZURE_CLIENT_ID");
            return new ManagedIdentityCredential(string.IsNullOrWhiteSpace(clientId)
                ? ManagedIdentityId.SystemAssigned
                : ManagedIdentityId.FromUserAssignedClientId(clientId));
        }

        return new ChainedTokenCredential(
            new AzureCliCredential(),
            new AzureDeveloperCliCredential(),
            new VisualStudioCredential(),
            new AzurePowerShellCredential());
    }

    public static bool IsRunningInAzure() =>
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("IDENTITY_ENDPOINT")) ||
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("MSI_ENDPOINT"));
}
