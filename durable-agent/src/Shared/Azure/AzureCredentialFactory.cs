using Azure.Core;
using Azure.Identity;
using DurableAgent.Shared.Options;
using Microsoft.Extensions.Options;

namespace DurableAgent.Shared.Azure;

/// <summary>
/// Provides the single shared <see cref="TokenCredential"/> every Azure SDK client and the App
/// Configuration provider use (spec §3.6). In production it pins a User-Assigned Managed Identity by
/// <c>clientId</c> (deterministic when multiple identities are attached); locally it chains
/// <see cref="DefaultAzureCredential"/>. Selection is by <c>ASPNETCORE_ENVIRONMENT</c>.
/// </summary>
public sealed class AzureCredentialFactory
{
    private readonly TokenCredential _credential;

    /// <summary>Initializes the factory, selecting the credential from the environment.</summary>
    /// <param name="azureOptions">Azure identity options carrying the UAMI clientId.</param>
    /// <param name="environmentName">The host environment name (e.g. <c>Development</c>, <c>Production</c>).</param>
    public AzureCredentialFactory(IOptions<AzureOptions> azureOptions, string environmentName)
    {
        ArgumentNullException.ThrowIfNull(azureOptions);
        _credential = IsDevelopment(environmentName)
            ? new DefaultAzureCredential()
            : BuildManagedIdentity(azureOptions.Value);
    }

    /// <summary>The shared credential to inject into every Azure SDK client.</summary>
    public TokenCredential Credential => _credential;

    /// <summary>Whether the given environment name denotes local development.</summary>
    /// <param name="environmentName">The host environment name.</param>
    /// <returns><see langword="true"/> for the <c>Development</c> environment.</returns>
    public static bool IsDevelopment(string? environmentName) =>
        string.Equals(environmentName, "Development", StringComparison.OrdinalIgnoreCase);

    private static ManagedIdentityCredential BuildManagedIdentity(AzureOptions options)
    {
        // Pinning the UAMI clientId is deterministic when a Container App has multiple identities.
        var id = string.IsNullOrWhiteSpace(options.ManagedIdentityClientId)
            ? ManagedIdentityId.SystemAssigned
            : ManagedIdentityId.FromUserAssignedClientId(options.ManagedIdentityClientId);
        return new ManagedIdentityCredential(id);
    }
}
