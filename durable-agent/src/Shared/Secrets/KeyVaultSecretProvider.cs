using Azure;
using Azure.Core;
using Azure.Security.KeyVault.Secrets;
using DurableAgent.Shared.Options;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace DurableAgent.Shared.Secrets;

/// <summary>
/// <see cref="ISecretProvider"/> backed by a Key Vault <see cref="SecretClient"/> and the shared
/// credential (spec §14.5). Reads secrets directly (no Key Vault references in App Configuration) and
/// caches each value in memory with a standard eviction TTL (<c>Secrets:CacheTtlSeconds</c>). Never
/// logs secret values.
/// </summary>
public sealed class KeyVaultSecretProvider : ISecretProvider
{
    private readonly SecretClient _client;
    private readonly IMemoryCache _cache;
    private readonly TimeSpan _ttl;

    /// <summary>Initializes the provider.</summary>
    /// <param name="keyVaultOptions">Key Vault options carrying the vault URI.</param>
    /// <param name="secretsOptions">Secret cache options.</param>
    /// <param name="credential">The shared Azure credential.</param>
    /// <param name="cache">The in-memory cache.</param>
    public KeyVaultSecretProvider(
        IOptions<KeyVaultOptions> keyVaultOptions,
        IOptions<SecretsOptions> secretsOptions,
        TokenCredential credential,
        IMemoryCache cache)
    {
        ArgumentNullException.ThrowIfNull(keyVaultOptions);
        ArgumentNullException.ThrowIfNull(secretsOptions);
        _client = KeyVaultClientFactory.Create(keyVaultOptions.Value, credential);
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _ttl = TimeSpan.FromSeconds(Math.Max(1, secretsOptions.Value.CacheTtlSeconds));
    }

    /// <inheritdoc />
    public async Task<string?> GetAsync(string name, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (_cache.TryGetValue<string>(CacheKey(name), out var cached))
        {
            return cached;
        }

        try
        {
            KeyVaultSecret secret = await _client.GetSecretAsync(name, cancellationToken: ct).ConfigureAwait(false);
            _cache.Set(CacheKey(name), secret.Value, _ttl);
            return secret.Value;
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public async Task<string> GetRequiredAsync(string name, CancellationToken ct)
    {
        return await GetAsync(name, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Required secret '{name}' was not found.");
    }

    /// <inheritdoc />
    public void Invalidate(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _cache.Remove(CacheKey(name));
    }

    private static string CacheKey(string name) => $"secret::{name}";
}
