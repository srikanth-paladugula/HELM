using Azure.Core;
using Azure.Security.KeyVault.Secrets;
using DurableAgent.Shared.Options;
using Microsoft.Extensions.Options;

namespace DurableAgent.Shared.Secrets;

/// <summary>
/// <see cref="ISecretWriter"/> backed by a Key Vault <see cref="SecretClient"/> and the shared
/// credential (spec §7.2). Never logs secret values.
/// </summary>
public sealed class KeyVaultSecretWriter : ISecretWriter
{
    private readonly SecretClient _client;

    /// <summary>Initializes the writer.</summary>
    /// <param name="keyVaultOptions">Key Vault options carrying the vault URI.</param>
    /// <param name="credential">The shared Azure credential.</param>
    public KeyVaultSecretWriter(IOptions<KeyVaultOptions> keyVaultOptions, TokenCredential credential)
    {
        ArgumentNullException.ThrowIfNull(keyVaultOptions);
        _client = KeyVaultClientFactory.Create(keyVaultOptions.Value, credential);
    }

    /// <inheritdoc />
    public async Task SetAsync(string name, string value, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        await _client.SetSecretAsync(name, value, ct).ConfigureAwait(false);
    }
}
