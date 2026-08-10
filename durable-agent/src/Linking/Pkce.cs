using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace DurableAgent.Linking;

/// <summary>A PKCE code verifier and its S256 challenge (spec §7.1).</summary>
/// <param name="Verifier">The code verifier (kept server-side, keyed by <c>state</c>).</param>
/// <param name="Challenge">The S256 code challenge (sent to GitHub).</param>
public sealed record PkcePair(string Verifier, string Challenge);

/// <summary>Generates PKCE verifier/challenge pairs (spec §7.1).</summary>
public static class PkceGenerator
{
    /// <summary>Creates a fresh PKCE pair using S256.</summary>
    /// <returns>The verifier and its challenge.</returns>
    public static PkcePair Create()
    {
        var verifier = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        return new PkcePair(verifier, challenge);
    }
}

/// <summary>
/// Server-side store for PKCE verifiers keyed by <c>state</c> (spec §7.1). The in-memory default is
/// per-replica; use a distributed cache when the API scales out.
/// </summary>
public interface IPkceStore
{
    /// <summary>Saves a verifier for a state.</summary>
    /// <param name="state">The signed state value.</param>
    /// <param name="verifier">The PKCE code verifier.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task that completes when saved.</returns>
    public Task SaveAsync(string state, string verifier, CancellationToken ct);

    /// <summary>Takes (and removes) the verifier for a state.</summary>
    /// <param name="state">The signed state value.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The verifier, or <see langword="null"/> if absent.</returns>
    public Task<string?> TakeAsync(string state, CancellationToken ct);
}

/// <summary>An in-memory <see cref="IPkceStore"/> (per-replica; swap for a distributed cache at scale).</summary>
public sealed class InMemoryPkceStore : IPkceStore
{
    private readonly ConcurrentDictionary<string, string> _verifiers = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public Task SaveAsync(string state, string verifier, CancellationToken ct)
    {
        _verifiers[state] = verifier;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<string?> TakeAsync(string state, CancellationToken ct) =>
        Task.FromResult(_verifiers.TryRemove(state, out var verifier) ? verifier : null);
}
