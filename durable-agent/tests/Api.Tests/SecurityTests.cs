using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using DurableAgent.Api.Security;
using DurableAgent.Contracts;
using DurableAgent.Shared.Cosmos;
using DurableAgent.Shared.Secrets;
using Microsoft.Extensions.Configuration;

namespace DurableAgent.Api.Tests;

/// <summary>Unit tests for the API security logic (spec §6.2/§6.5 — Phase 8 verify).</summary>
public sealed class SecurityTests
{
    [Fact]
    public async Task WebhookVerifier_AcceptsValidSignatureWithinWindow()
    {
        var (verifier, time) = BuildVerifier("secret-key");
        var body = Encoding.UTF8.GetBytes("""{"conversationId":"conv-1"}""");
        var ts = time.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var sig = Sign("secret-key", ts, body);

        Assert.True(await verifier.VerifyAsync("github", sig, ts, body, CancellationToken.None));
    }

    [Fact]
    public async Task WebhookVerifier_RejectsTamperedSignature()
    {
        var (verifier, time) = BuildVerifier("secret-key");
        var body = Encoding.UTF8.GetBytes("""{"conversationId":"conv-1"}""");
        var ts = time.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);

        Assert.False(await verifier.VerifyAsync("github", "00" + Sign("secret-key", ts, body)[2..], ts, body, CancellationToken.None));
    }

    [Fact]
    public async Task WebhookVerifier_RejectsExpiredTimestamp()
    {
        var (verifier, time) = BuildVerifier("secret-key");
        var body = Encoding.UTF8.GetBytes("{}");
        var oldTs = (time.GetUtcNow().ToUnixTimeSeconds() - 600).ToString(CultureInfo.InvariantCulture);
        var sig = Sign("secret-key", oldTs, body);

        Assert.False(await verifier.VerifyAsync("github", sig, oldTs, body, CancellationToken.None));
    }

    [Fact]
    public async Task WebhookVerifier_RejectsUnknownSource()
    {
        var (verifier, time) = BuildVerifier("secret-key", knownSource: "github");
        var body = Encoding.UTF8.GetBytes("{}");
        var ts = time.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var sig = Sign("secret-key", ts, body);

        Assert.False(await verifier.VerifyAsync("unknown", sig, ts, body, CancellationToken.None));
    }

    [Fact]
    public async Task OwnershipService_ReturnsNullWhenNotOwned()
    {
        var store = new FakeConversationStore();
        var own = new OwnershipService(store);

        Assert.Null(await own.GetOwnedAsync("oid-1", "conv-x", CancellationToken.None));
    }

    [Fact]
    public async Task OwnershipService_ReturnsSummaryWhenOwned()
    {
        var store = new FakeConversationStore();
        store.Seed(new ConversationSummary("conv-1", "oid-1", null, "active", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, 0));
        var own = new OwnershipService(store);

        var conv = await own.GetOwnedAsync("oid-1", "conv-1", CancellationToken.None);

        Assert.NotNull(conv);
        Assert.Equal("oid-1", conv!.OwnerOid);
    }

    private static (WebhookVerifier verifier, FixedTimeProvider time) BuildVerifier(string secret, string knownSource = "github")
    {
        var secrets = new FakeSecretProvider();
        secrets.Set(SecretNames.WebhookSign(knownSource), secret);
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [ConfigKeys.WebhookSignatureToleranceSeconds] = "300" })
            .Build();
        var time = new FixedTimeProvider(DateTimeOffset.UnixEpoch.AddDays(1000));
        return (new WebhookVerifier(secrets, config, time), time);
    }

    private static string Sign(string key, string timestamp, byte[] body)
    {
        var signed = new byte[Encoding.UTF8.GetByteCount(timestamp) + 1 + body.Length];
        var n = Encoding.UTF8.GetBytes(timestamp, signed);
        signed[n] = (byte)'.';
        body.CopyTo(signed, n + 1);
        return Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), signed));
    }

    private sealed class FakeSecretProvider : ISecretProvider
    {
        private readonly Dictionary<string, string> _s = new(StringComparer.Ordinal);

        public void Set(string name, string value) => _s[name] = value;

        public Task<string?> GetAsync(string name, CancellationToken ct) => Task.FromResult(_s.TryGetValue(name, out var v) ? v : null);

        public Task<string> GetRequiredAsync(string name, CancellationToken ct) => Task.FromResult(_s[name]);

        public void Invalidate(string name) => _s.Remove(name);
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeConversationStore : IConversationStore
    {
        private readonly Dictionary<string, ConversationSummary> _c = new(StringComparer.Ordinal);

        public void Seed(ConversationSummary c) => _c[$"{c.OwnerOid}/{c.ConversationId}"] = c;

        public Task UpsertAsync(ConversationSummary conversation, CancellationToken ct)
        {
            _c[$"{conversation.OwnerOid}/{conversation.ConversationId}"] = conversation;
            return Task.CompletedTask;
        }

        public Task<ConversationSummary?> GetAsync(string ownerOid, string conversationId, CancellationToken ct) =>
            Task.FromResult(_c.TryGetValue($"{ownerOid}/{conversationId}", out var c) ? c : null);

        public Task<Page<ConversationSummary>> ListAsync(string ownerOid, string? cursor, int limit, CancellationToken ct) =>
            Task.FromResult(new Page<ConversationSummary>(_c.Values.Where(c => c.OwnerOid == ownerOid).ToList(), null));

        public Task DeleteAsync(string ownerOid, string conversationId, CancellationToken ct)
        {
            _c.Remove($"{ownerOid}/{conversationId}");
            return Task.CompletedTask;
        }

        public Task<ConversationSummary?> GetByIdAsync(string conversationId, CancellationToken ct) =>
            Task.FromResult(_c.Values.FirstOrDefault(c => c.ConversationId == conversationId));
    }
}
