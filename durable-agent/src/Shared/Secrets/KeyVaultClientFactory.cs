using Azure.Core;
using Azure.Core.Pipeline;
using Azure.Security.KeyVault.Secrets;
using DurableAgent.Shared.Options;

namespace DurableAgent.Shared.Secrets;

/// <summary>
/// Builds a <see cref="SecretClient"/>, optionally accepting a self-signed TLS certificate for a
/// local Key Vault emulator (spec §14.1/§14.5). Certificate validation is only relaxed when
/// <see cref="KeyVaultOptions.DisableServerCertificateValidation"/> is set for local development.
/// </summary>
internal static class KeyVaultClientFactory
{
    public static SecretClient Create(KeyVaultOptions options, TokenCredential credential)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (!options.DisableServerCertificateValidation)
        {
            return new SecretClient(new Uri(options.Uri), credential);
        }

        var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator,
        };
        var clientOptions = new SecretClientOptions { Transport = new HttpClientTransport(handler) };
        return new SecretClient(new Uri(options.Uri), credential, clientOptions);
    }
}
